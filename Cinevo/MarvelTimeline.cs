namespace Cinevo;

internal static class MarvelTimeline
{
    // Disney+ MCU Complete Timeline, with Brand New Day placed using the December 2026 GamesRadar chronology.
    // https://www.disneyplus.com/pt-br/browse/page-60f4707d-19bb-4c0c-9390-ab269137be50
    // https://thedirect.com/article/disney-plus-mcu-timeline-visionquest-season-1
    // https://www.gamesradar.com/how-to-watch-marvel-movies-in-order-mcu/
    private static readonly (string MediaType, int Id)[] Ordered =
    [
        ("series", 241388), // Eyes of Wakanda
        ("movie", 1771), // Captain America: The First Avenger
        ("movie", 211387), // Agent Carter one-shot
        ("movie", 299537), // Captain Marvel
        ("movie", 1726), // Iron Man
        ("movie", 10138), // Iron Man 2
        ("movie", 1724), // The Incredible Hulk
        ("movie", 76535), // A Funny Thing Happened on the Way to Thor's Hammer
        ("movie", 10195), // Thor
        ("movie", 76122), // The Consultant
        ("movie", 24428), // The Avengers
        ("movie", 134758), // Item 47
        ("movie", 76338), // Thor: The Dark World
        ("movie", 68721), // Iron Man 3
        ("movie", 253980), // All Hail the King
        ("movie", 100402), // Captain America: The Winter Soldier
        ("movie", 118340), // Guardians of the Galaxy
        ("movie", 283995), // Guardians of the Galaxy Vol. 2
        ("series", 232125), // I Am Groot
        ("series", 61889), // Daredevil
        ("series", 38472), // Jessica Jones
        ("movie", 99861), // Avengers: Age of Ultron
        ("movie", 102899), // Ant-Man
        ("series", 62126), // Luke Cage
        ("series", 62127), // Iron Fist
        ("series", 62285), // The Defenders
        ("movie", 271110), // Captain America: Civil War
        ("movie", 497698), // Black Widow
        ("movie", 284054), // Black Panther
        ("series", 67178), // The Punisher
        ("movie", 315635), // Spider-Man: Homecoming
        ("movie", 284052), // Doctor Strange
        ("movie", 284053), // Thor: Ragnarok
        ("movie", 363088), // Ant-Man and the Wasp
        ("movie", 299536), // Avengers: Infinity War
        ("movie", 299534), // Avengers: Endgame
        ("series", 84958), // Loki
        ("series", 91363), // What If...?
        ("series", 138505), // Marvel Zombies
        ("series", 85271), // WandaVision
        ("movie", 566525), // Shang-Chi and the Legend of the Ten Rings
        ("series", 88396), // The Falcon and the Winter Soldier
        ("movie", 429617), // Spider-Man: Far From Home
        ("movie", 524434), // Eternals
        ("movie", 634649), // Spider-Man: No Way Home
        ("movie", 453395), // Doctor Strange in the Multiverse of Madness
        ("series", 88329), // Hawkeye
        ("series", 92749), // Moon Knight
        ("movie", 505642), // Black Panther: Wakanda Forever
        ("series", 122226), // Echo
        ("series", 92783), // She-Hulk: Attorney at Law
        ("series", 92782), // Ms. Marvel
        ("movie", 616037), // Thor: Love and Thunder
        ("series", 118224), // Ironheart
        ("movie", 894205), // Werewolf by Night
        ("movie", 774752), // The Guardians of the Galaxy Holiday Special
        ("movie", 640146), // Ant-Man and the Wasp: Quantumania
        ("movie", 447365), // Guardians of the Galaxy Vol. 3
        ("series", 114472), // Secret Invasion
        ("movie", 609681), // The Marvels
        ("movie", 533535), // Deadpool & Wolverine
        ("series", 138501), // Agatha All Along
        ("series", 202555), // Daredevil: Born Again
        ("movie", 822119), // Captain America: Brave New World
        ("movie", 986056), // Thunderbolts*
        ("movie", 617126), // The Fantastic Four: First Steps
        ("series", 198178), // Wonder Man
        ("movie", 1439930), // The Punisher: One Last Kill
        ("movie", 969681), // Spider-Man: Brand New Day
        ("series", 213375) // VisionQuest
    ];

    private static readonly Dictionary<(string, int), int> Positions = Ordered
        .Select((key, position) => (key, position))
        .ToDictionary(item => item.key, item => item.position);

    internal static int? Position(string mediaType, int? id) =>
        id is int tmdbId && Positions.TryGetValue((mediaType, tmdbId), out var position) ? position : null;
}
