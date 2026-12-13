using Cinevo;
using System.Text.Json;

static class PersonalSpaceTests
{
    internal static void Run(string root)
    {
        static void Require(bool valid,string error) { if (!valid) throw new Exception(error); }
        var first = new Movie { Title="Piloto", HistoryId="one", Favorite=true, ResumeMilliseconds=13200 };
        var other = new Movie { Title="Segundo", HistoryId="two", ImportedOnly=true };
        var space = new PersonalSpace { Watchlist=["two","one"], Series = new()
            { ["teste"] = new("por","off",new() { [2]=65000 }) } };
        var library = new Library { Movies = [first,other], Spaces = new() { ["principal"]=space, ["another"]=new() } };
        var loaded = JsonSerializer.Deserialize<Library>(JsonSerializer.Serialize(library))!;
        var saved = loaded.Spaces["principal"];
        Require(saved.OrderedMovies(loaded.Movies).Select(m=>m.Title).SequenceEqual(["Segundo","Piloto"]), "Ordem da lista");
        Require(!loaded.Spaces["another"].OrderedMovies(loaded.Movies).Any(), "Separação dos perfis");
        Require(saved.Series["teste"].IntroEnds![2] == 65000 && saved.Series["teste"].Subtitle == "off", "Abertura e idioma");
        Require(SeriesLanguage.Identify("pt-BR","") == SeriesLanguage.Identify(null,"Faixa 2 [Português]"), "Idioma independente da faixa");
        Require(SeriesLanguage.Identify("und","Track 2") == "", "Evitar idioma inventado");
        Require(PersonalSpace.ValidKeys(saved.Keys) && !PersonalSpace.ValidKeys(new(saved.Keys) { ["mute"]="Space" }), "Atalhos únicos");

        var moved = Directory.CreateDirectory(Path.Combine(root,"relocated")).FullName;
        try
        {
            var original = Path.Combine(root,"old","Piloto.mp4");
            var target = Path.Combine(moved,"Piloto.mp4");
            File.WriteAllText(target,"video");
            var catalog = new[] { (original,5L) };
            var found = VideoRelinker.Find(catalog,moved,default);
            Require(found.Links.Single().Target == target, "Recuperar vídeo pelo nome e tamanho");
            Require(VideoRelinker.Find([(original,6L)],moved,default).Links.Length == 0,"Ignorar tamanho diferente");
            Require(VideoRelinker.Find([(original,5L),(target,5L)],moved,default).Links.Length == 0,"Não substituir vídeo existente");
            var duplicate = Directory.CreateDirectory(Path.Combine(moved,"sub")).FullName;
            File.Copy(target,Path.Combine(duplicate,"Piloto.mp4"));
            Require(VideoRelinker.Find(catalog,moved,default).Links.Length == 0,"Não escolher entre duplicatas");
        }
        finally { Directory.Delete(moved,true); }
        Console.WriteLine("PASS: listas, atalhos, idioma, abertura e reconexão segura.");
    }
}
