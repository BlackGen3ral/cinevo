"""Local BitTorrent worker. The parent controls it through private standard streams."""

import json
import os
from pathlib import Path
import queue
import sys
import threading
import time

import libtorrent as lt


def atomic_write(path, data):
    temporary = path.with_suffix(path.suffix + ".tmp")
    temporary.write_bytes(data)
    os.replace(temporary, path)


class TorrentEngine:
    def __init__(self, directory, test=False):
        self.directory = directory
        directory.mkdir(parents=True, exist_ok=True)
        self.catalog = directory / "queue.json"
        self.state = {"items": {}, "limit": 0, "active": 3}
        if self.catalog.exists():
            self.state.update(json.loads(self.catalog.read_text(encoding="utf-8")))
        self.items = self.state["items"]
        self.handles = {}
        self.errors = {}
        self.pending = set()
        self.last_checkpoint = time.monotonic()
        self.session = lt.session({
            "listen_interfaces": "127.0.0.1:0" if test else "0.0.0.0:0,[::]:0",
            "enable_upnp": False, "enable_natpmp": False,
            "enable_dht": not test, "enable_lsd": not test,
            "alert_mask": int(lt.alert.category_t.storage_notification | lt.alert.category_t.error_notification),
            "active_downloads": self.state["active"], "active_limit": self.state["active"] + 5,
            "auto_manage_interval": 2,
            "download_rate_limit": self.state["limit"] * 1024
        })
        for key, item in self.items.items():
            try:
                self.attach(key, item)
            except (RuntimeError, ValueError, OSError) as error:
                self.errors[key] = str(error)

    def persist(self):
        atomic_write(self.catalog, json.dumps(self.state, ensure_ascii=False).encode("utf-8"))

    def checkpoint_path(self, key):
        return self.directory / (key + ".fastresume")

    def attach(self, key, item):
        if not Path(item["folder"]).is_dir():
            raise ValueError("A pasta de destino não está disponível.")
        magnet = lt.parse_magnet_uri(item["magnet"])
        params = magnet
        try:
            cached = lt.read_resume_data(self.checkpoint_path(key).read_bytes())
            if str(cached.info_hashes.v1) == key or str(cached.info_hashes.v2) == key:
                params = cached
                params.trackers = list(dict.fromkeys(list(cached.trackers) + list(magnet.trackers)))
        except (FileNotFoundError, RuntimeError, ValueError):
            pass
        params.save_path = item["folder"]
        params.storage_mode = lt.storage_mode_t.storage_mode_sparse
        params.flags &= ~(lt.torrent_flags.paused | lt.torrent_flags.upload_mode)
        params.flags |= lt.torrent_flags.auto_managed
        if item["paused"]:
            params.flags &= ~lt.torrent_flags.auto_managed
            params.flags |= lt.torrent_flags.paused
        if item["metadata"]:
            # Manual upload mode receives metadata without requesting any payload.
            params.flags &= ~lt.torrent_flags.auto_managed
            params.flags |= lt.torrent_flags.upload_mode
        handle = self.session.add_torrent(params)
        self.handles[key] = handle
        self.errors.pop(key, None)
        if not item["paused"]:
            self.connect_known_peers(handle, magnet)
        if handle.torrent_file():
            self.priorities(key, item)

    def priorities(self, key, item=None):
        handle = self.handles[key]
        info = handle.torrent_file()
        if not info:
            return
        wanted = (item or self.items[key])["priorities"]
        if wanted:
            handle.prioritize_files([wanted.get(str(i), 4) for i in range(info.num_files())])

    @staticmethod
    def connect_known_peers(handle, magnet):
        for address in magnet.peers:
            handle.connect_peer(address)

    def checkpoint(self, key, flush=False):
        handle = self.handles.get(key)
        if handle is None or key in self.pending:
            return
        flags = lt.save_resume_flags_t.save_info_dict
        if flush:
            flags |= lt.save_resume_flags_t.flush_disk_cache
        handle.save_resume_data(flags)
        self.pending.add(key)

    def alerts(self):
        for alert in self.session.pop_alerts():
            if not isinstance(alert, (lt.save_resume_data_alert, lt.save_resume_data_failed_alert)):
                continue
            key = next((key for key, value in self.handles.items() if value == alert.handle), None)
            if key is None:
                continue
            self.pending.discard(key)
            if isinstance(alert, lt.save_resume_data_alert):
                atomic_write(self.checkpoint_path(key), lt.write_resume_data_buf(alert.params))

    def transfer(self, key, priority):
        item = self.items[key]
        handle = self.handles.get(key)
        status = handle.status() if handle is not None else None
        state = "error"
        speed = size = done = 0
        progress = 0.0
        if status is not None:
            speed, size, done = status.download_payload_rate, status.total_wanted, status.total_wanted_done
            if status.errc.value():
                state = "error"
            elif item["metadata"] and status.has_metadata:
                state = "pausedDL"
            elif status.is_finished:
                state = "pausedUP" if item["paused"] else "uploading"
                progress = 1.0
            elif item["paused"]:
                state = "pausedDL"
            elif not status.has_metadata:
                state = "metaDL"
            elif status.paused:
                state = "queuedDL"
            elif str(status.state).startswith("checking"):
                state = "checkingDL"
            else:
                state = "downloading" if speed > 0 or status.num_peers else "stalledDL"
            if size > 0 and progress != 1:
                progress = min(0.999999, done / size)
        return {
            "hash": key, "name": (status.name if status is not None else "") or item["name"],
            "progress": progress, "size": size, "completed": done, "dlspeed": speed,
            "eta": max(0, (size - done + speed - 1) // speed) if speed > 0 else -1,
            "state": state, "save_path": item["folder"],
            "num_seeds": status.num_seeds if status is not None else -1,
            "num_leechs": max(0, status.num_peers - status.num_seeds) if status is not None else -1,
            "priority": priority
        }

    def execute(self, method, payload):
        if method == "list":
            key = payload.get("hash")
            return [self.transfer(item, priority) for priority, item in enumerate(self.items, 1)
                    if key is None or item == key]
        if method == "preferences":
            return {"dl_limit": self.state["limit"], "max_active_downloads": self.state["active"]}
        if method == "configure":
            self.state["limit"] = max(0, payload.get("dl_limit", self.state["limit"]))
            self.state["active"] = payload.get("max_active_downloads", self.state["active"])
            self.persist()
            self.session.apply_settings({"download_rate_limit": self.state["limit"] * 1024,
                "active_downloads": self.state["active"], "active_limit": self.state["active"] + 5})
            return None
        if method == "network":
            return {"connection_status": "listening" if self.session.is_listening() else "disconnected",
                    "dht_nodes": -1}
        if method == "add":
            key = payload["hash"]
            if key in self.items:
                raise ValueError("Esse torrent já está na fila do Cinevo.")
            magnet = lt.parse_magnet_uri(payload["magnet"])
            item = {"magnet": payload["magnet"], "folder": payload["folder"],
                    "name": magnet.name or key, "paused": False,
                    "metadata": payload["metadata"], "priorities": {}}
            self.attach(key, item)
            self.items[key] = item
            try:
                self.persist()
            except OSError:
                self.session.remove_torrent(self.handles.pop(key))
                del self.items[key]
                raise
            return None

        key = payload["hash"]
        if key not in self.items:
            raise ValueError("A transferência não está mais na fila.")
        item = self.items[key]
        handle = self.handles.get(key)
        if method == "remove":
            del self.items[key]
            try:
                self.persist()
            except OSError:
                self.items[key] = item
                raise
            self.pending.discard(key)
            if handle is not None:
                self.session.remove_torrent(self.handles.pop(key))
            self.checkpoint_path(key).unlink(missing_ok=True)
            self.errors.pop(key, None)
            return None
        if method in ("topPrio", "bottomPrio"):
            ordered = [(h, entry) for h, entry in self.items.items() if h != key]
            ordered.insert(0 if method == "topPrio" else len(ordered), (key, item))
            self.items = self.state["items"] = dict(ordered)
            self.persist()
            if handle is not None:
                (handle.queue_position_top if method == "topPrio" else handle.queue_position_bottom)()
            return None
        if handle is None and method == "run" and payload["start"]:
            self.attach(key, item)
            handle = self.handles[key]
        if handle is None:
            raise ValueError(self.errors.get(key) or "A transferência não está disponível.")
        if method == "run":
            item["paused"] = not payload["start"]
            if payload["start"]:
                if item["metadata"] and not item["priorities"]:
                    info = handle.torrent_file()
                    if info:
                        handle.prioritize_files([4] * info.num_files())
                item["metadata"] = False
                handle.unset_flags(lt.torrent_flags.upload_mode)
                handle.set_flags(lt.torrent_flags.auto_managed)
                handle.resume()
                self.connect_known_peers(handle, lt.parse_magnet_uri(item["magnet"]))
            else:
                handle.unset_flags(lt.torrent_flags.auto_managed)
                handle.pause()
            self.persist()
            self.checkpoint(key)
        elif method == "announce":
            handle.force_reannounce()
            handle.force_dht_announce()
            self.connect_known_peers(handle, lt.parse_magnet_uri(item["magnet"]))
        elif method == "trackers":
            return [{"url": tracker["url"], "status": -1, "num_peers": -1, "num_seeds": -1, "msg": ""}
                    for tracker in handle.trackers()]
        elif method == "files":
            info = handle.torrent_file()
            if not info:
                return []
            files, downloaded = info.files(), handle.file_progress()
            return [{"index": i, "name": files.file_path(i), "progress":
                     min(1, downloaded[i] / size) if size and len(downloaded) > i else 0,
                     "priority": item["priorities"].get(str(i), 4), "size": size}
                    for i in range(files.num_files()) if not files.file_flags(i) & files.flag_pad_file
                    for size in [files.file_size(i)]]
        elif method == "filePrio":
            for index in payload["indexes"]:
                item["priorities"][str(index)] = payload["priority"]
            self.priorities(key)
            self.persist()
        else:
            raise ValueError("Operação de torrent inválida.")
        return None

    def periodic(self):
        self.alerts()
        if time.monotonic() - self.last_checkpoint >= 20:
            for key in self.handles:
                self.checkpoint(key)
            self.last_checkpoint = time.monotonic()

    def close(self):
        self.alerts()
        deadline = time.monotonic() + 5
        # Finish earlier snapshots before asking for a final disk-flushed snapshot.
        while self.pending and time.monotonic() < deadline:
            self.session.wait_for_alert(100)
            self.alerts()
        self.session.pause()
        for key in self.handles:
            self.checkpoint(key, flush=True)
        while self.pending and time.monotonic() < deadline:
            self.session.wait_for_alert(100)
            self.alerts()


def main():
    inbox = queue.Queue(maxsize=16)

    def receive():
        for line in sys.stdin.buffer:
            inbox.put(line)
        inbox.put(None)

    engine = TorrentEngine(Path(sys.argv[1]), "--test-loopback" in sys.argv[2:])
    threading.Thread(target=receive, daemon=True).start()
    try:
        while True:
            try:
                engine.periodic()
                line = inbox.get(timeout=.2)
            except queue.Empty:
                continue
            if line is None:
                break
            try:
                request = json.loads(line)
                result = {"data": engine.execute(request["method"], request["payload"])}
            except (OSError, RuntimeError, ValueError, KeyError) as error:
                result = {"error": str(error)}
            print(json.dumps(result, ensure_ascii=True), flush=True)
    finally:
        engine.close()


if __name__ == "__main__":
    main()
