"""Transfer a synthetic file over loopback and verify the real queue and resume data."""

import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import time

import libtorrent as lt


def wait_for(check, label, seconds=42):
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        result = check()
        if result:
            return result
        time.sleep(.25)
    raise AssertionError(label)


class Worker:
    def __init__(self, bundle, records):
        self.child = subprocess.Popen([
            sys.executable, "-I", "-B", str(bundle / "worker.py"), str(records), "--test-loopback"
        ], cwd=bundle, stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, encoding="utf-8",
            creationflags=subprocess.CREATE_NO_WINDOW)

    def call(self, method, **payload):
        self.child.stdin.write(json.dumps({"method": method, "payload": payload}) + "\n")
        self.child.stdin.flush()
        response = self.child.stdout.readline()
        if not response:
            raise AssertionError("O motor integrado encerrou antes de responder.")
        result = json.loads(response)
        assert "error" not in result, result
        return result["data"]

    def __enter__(self):
        return self

    def __exit__(self, *_):
        self.child.stdin.close()
        try:
            assert self.child.wait(timeout=10) == 0
        finally:
            if self.child.poll() is None:
                self.child.kill()
                self.child.wait()
            self.child.stdout.close()


def main():
    bundle = Path(sys.argv[1]).resolve()
    with tempfile.TemporaryDirectory(prefix="CinevoTorrentTest-") as temp:
        directory = Path(temp)
        seed_path = directory / "origem"
        destination = directory / "destino"
        records = directory / "fila"
        seed_path.mkdir()
        destination.mkdir()
        name = "Trecho de teste.mp4"
        content = hashlib.shake_256(b"synthetic Cinevo loopback fixture").digest(768 * 1024)
        (seed_path / name).write_bytes(content)
        storage = lt.file_storage()
        storage.add_file(name, len(content))
        builder = lt.create_torrent(storage, 16384, lt.create_torrent.v1_only)
        lt.set_piece_hashes(builder, str(seed_path))
        torrent = lt.torrent_info(builder.generate())
        key = str(torrent.info_hashes().v1)
        seeder = lt.session({"listen_interfaces": "127.0.0.1:0", "enable_dht": False,
                             "enable_lsd": False, "enable_upnp": False, "enable_natpmp": False})
        peer_class = seeder.get_peer_class(seeder.local_peer_class_id)
        peer_class["upload_limit"] = 96 * 1024
        seeder.set_peer_class(seeder.local_peer_class_id, peer_class)
        params = lt.add_torrent_params()
        params.ti = torrent
        params.save_path = str(seed_path)
        params.flags |= lt.torrent_flags.seed_mode
        seeder.add_torrent(params)
        wait_for(seeder.is_listening, "O semeador de teste não abriu a porta.")
        magnet = lt.make_magnet_uri(torrent) + f"&x.pe=127.0.0.1:{seeder.listen_port()}"

        with Worker(bundle, records) as client:
            client.call("configure", dl_limit=64, max_active_downloads=2)
            client.call("add", hash=key, magnet=magnet, folder=str(destination), metadata=True)
            files = wait_for(lambda: client.call("files", hash=key), "O magnet não recebeu os metadados.")
            assert files[0]["name"] == name and files[0]["size"] == len(content), files
            info = client.call("list", hash=key)[0]
            assert info["state"] == "pausedDL" and info["completed"] == 0, info
            client.call("filePrio", hash=key, indexes=[files[0]["index"]], priority=1)
            client.call("run", hash=key, start=True)

            def partial():
                info = client.call("list", hash=key)[0]
                return info if 0 < info["completed"] < len(content) and info["dlspeed"] > 0 else None

            progressed = wait_for(partial, "A transferência não informou progresso e velocidade reais.")
            client.call("run", hash=key, start=False)
            assert client.call("list", hash=key)[0]["state"] == "pausedDL"

        assert (records / (key + ".fastresume")).stat().st_size > 0
        with Worker(bundle, records) as client:
            info = wait_for(lambda: next((entry for entry in client.call("list", hash=key)
                           if entry["completed"] >= progressed["completed"]), None),
                            "A fila reaberta perdeu os blocos baixados.")
            assert info["state"] == "pausedDL", info
            client.call("configure", dl_limit=0)
            client.call("run", hash=key, start=True)
            client.call("announce", hash=key)
            wait_for(lambda: client.call("list", hash=key)[0]["progress"] == 1,
                     "A transferência não terminou depois de retomar.")
            output = destination / name
            assert output.read_bytes() == content
            client.call("remove", hash=key)
            assert client.call("list") == [] and output.exists()
        seeder.pause()
    print("PASS: magnet, seleção de arquivo, bytes e velocidade reais, pausa, fila persistida, retomada e conteúdo verificado.")


if __name__ == "__main__":
    main()
