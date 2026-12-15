using Cinevo;

internal static class WebProfileTests
{
    public static void Run(string root)
    {
        var data = Path.Combine(root, "web-profile-fixture");
        var sessions = WebProfiles.Sessions(data);
        var old = Directory.CreateDirectory(Path.Combine(sessions, Guid.NewGuid().ToString("N")));
        var active = Directory.CreateDirectory(Path.Combine(sessions, Guid.NewGuid().ToString("N")));
        var recent = Directory.CreateDirectory(Path.Combine(sessions, Guid.NewGuid().ToString("N")));
        var unrelated = Directory.CreateDirectory(Path.Combine(sessions, "keep"));
        var legacy = Directory.CreateDirectory(Path.Combine(data, "web-profile"));
        var library = Path.Combine(data, "library.json");
        File.WriteAllText(library, "catálogo");

        using (File.Create(Path.Combine(active.FullName, "lockfile"), 4096, FileOptions.None))
        {
            foreach (var entry in new[] { old, active, unrelated, legacy })
                Directory.SetLastWriteTimeUtc(entry.FullName, DateTime.UtcNow.AddDays(-1));
            WebProfiles.CleanAbandoned(data);
            if (Directory.Exists(old.FullName) || Directory.Exists(legacy.FullName) ||
                !Directory.Exists(active.FullName) || !Directory.Exists(recent.FullName) ||
                !Directory.Exists(unrelated.FullName) || File.ReadAllText(library) != "catálogo")
                throw new Exception("A limpeza precisa preservar o perfil ativo, sessões novas e o catálogo.");
        }
        WebProfiles.RemoveClosedAsync(data, active.FullName).GetAwaiter().GetResult();
        if (Directory.Exists(active.FullName)) throw new Exception("A sessão encerrada deve ser removida.");
        Console.WriteLine("PASS: limpeza de sessões antigas e encerradas, sessão ativa e catálogo preservados.");
    }
}
