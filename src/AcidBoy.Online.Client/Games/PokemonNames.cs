namespace AcidBoy.Online.Games;

/// <summary>
/// Pokémon species names, generated from pret's disassemblies (pokered data/pokemon/names.asm,
/// pokecrystal data/pokemon/names.asm and pokeemerald include/constants/species.h). Gen 1 games store
/// species by an internal index (1 = Rhydon); Gen 2 by Pokédex number (1 = Bulbasaur; 253 = Egg); Gen 3
/// by Pokédex number up to Celebi (251), then 25 unused "?" slots, then the Hoenn Pokémon in their own
/// order from 277 (Treecko) to 411 (Chimecho), and 412 = Egg.
/// </summary>
internal static class PokemonNames
{
    /// <summary>Gen 1 internal species index 1..190.</summary>
    private static readonly string[] Gen1 =
    [
        "Rhydon", "Kangaskhan", "Nidoran♂", "Clefairy", "Spearow", "Voltorb", "Nidoking", "Slowbro",
        "Ivysaur", "Exeggutor", "Lickitung", "Exeggcute", "Grimer", "Gengar", "Nidoran♀", "Nidoqueen",
        "Cubone", "Rhyhorn", "Lapras", "Arcanine", "Mew", "Gyarados", "Shellder", "Tentacool",
        "Gastly", "Scyther", "Staryu", "Blastoise", "Pinsir", "Tangela", "MissingNo.", "MissingNo.",
        "Growlithe", "Onix", "Fearow", "Pidgey", "Slowpoke", "Kadabra", "Graveler", "Chansey",
        "Machoke", "Mr. Mime", "Hitmonlee", "Hitmonchan", "Arbok", "Parasect", "Psyduck", "Drowzee",
        "Golem", "MissingNo.", "Magmar", "MissingNo.", "Electabuzz", "Magneton", "Koffing", "MissingNo.",
        "Mankey", "Seel", "Diglett", "Tauros", "MissingNo.", "MissingNo.", "MissingNo.", "Farfetch'd",
        "Venonat", "Dragonite", "MissingNo.", "MissingNo.", "MissingNo.", "Doduo", "Poliwag", "Jynx",
        "Moltres", "Articuno", "Zapdos", "Ditto", "Meowth", "Krabby", "MissingNo.", "MissingNo.",
        "MissingNo.", "Vulpix", "Ninetales", "Pikachu", "Raichu", "MissingNo.", "MissingNo.", "Dratini",
        "Dragonair", "Kabuto", "Kabutops", "Horsea", "Seadra", "MissingNo.", "MissingNo.", "Sandshrew",
        "Sandslash", "Omanyte", "Omastar", "Jigglypuff", "Wigglytuff", "Eevee", "Flareon", "Jolteon",
        "Vaporeon", "Machop", "Zubat", "Ekans", "Paras", "Poliwhirl", "Poliwrath", "Weedle",
        "Kakuna", "Beedrill", "MissingNo.", "Dodrio", "Primeape", "Dugtrio", "Venomoth", "Dewgong",
        "MissingNo.", "MissingNo.", "Caterpie", "Metapod", "Butterfree", "Machamp", "MissingNo.", "Golduck",
        "Hypno", "Golbat", "Mewtwo", "Snorlax", "Magikarp", "MissingNo.", "MissingNo.", "Muk",
        "MissingNo.", "Kingler", "Cloyster", "MissingNo.", "Electrode", "Clefable", "Weezing", "Persian",
        "Marowak", "MissingNo.", "Haunter", "Abra", "Alakazam", "Pidgeotto", "Pidgeot", "Starmie",
        "Bulbasaur", "Venusaur", "Tentacruel", "MissingNo.", "Goldeen", "Seaking", "MissingNo.", "MissingNo.",
        "MissingNo.", "MissingNo.", "Ponyta", "Rapidash", "Rattata", "Raticate", "Nidorino", "Nidorina",
        "Geodude", "Porygon", "Aerodactyl", "MissingNo.", "Magnemite", "MissingNo.", "MissingNo.", "Charmander",
        "Squirtle", "Charmeleon", "Wartortle", "Charizard", "MissingNo.", "MissingNo.", "MissingNo.", "MissingNo.",
        "Oddish", "Gloom", "Vileplume", "Bellsprout", "Weepinbell", "Victreebel"
    ];

    /// <summary>Gen 2 Pokédex number 1..256.</summary>
    private static readonly string[] Gen2 =
    [
        "Bulbasaur", "Ivysaur", "Venusaur", "Charmander", "Charmeleon", "Charizard", "Squirtle", "Wartortle",
        "Blastoise", "Caterpie", "Metapod", "Butterfree", "Weedle", "Kakuna", "Beedrill", "Pidgey",
        "Pidgeotto", "Pidgeot", "Rattata", "Raticate", "Spearow", "Fearow", "Ekans", "Arbok",
        "Pikachu", "Raichu", "Sandshrew", "Sandslash", "Nidoran♀", "Nidorina", "Nidoqueen", "Nidoran♂",
        "Nidorino", "Nidoking", "Clefairy", "Clefable", "Vulpix", "Ninetales", "Jigglypuff", "Wigglytuff",
        "Zubat", "Golbat", "Oddish", "Gloom", "Vileplume", "Paras", "Parasect", "Venonat",
        "Venomoth", "Diglett", "Dugtrio", "Meowth", "Persian", "Psyduck", "Golduck", "Mankey",
        "Primeape", "Growlithe", "Arcanine", "Poliwag", "Poliwhirl", "Poliwrath", "Abra", "Kadabra",
        "Alakazam", "Machop", "Machoke", "Machamp", "Bellsprout", "Weepinbell", "Victreebel", "Tentacool",
        "Tentacruel", "Geodude", "Graveler", "Golem", "Ponyta", "Rapidash", "Slowpoke", "Slowbro",
        "Magnemite", "Magneton", "Farfetch'd", "Doduo", "Dodrio", "Seel", "Dewgong", "Grimer",
        "Muk", "Shellder", "Cloyster", "Gastly", "Haunter", "Gengar", "Onix", "Drowzee",
        "Hypno", "Krabby", "Kingler", "Voltorb", "Electrode", "Exeggcute", "Exeggutor", "Cubone",
        "Marowak", "Hitmonlee", "Hitmonchan", "Lickitung", "Koffing", "Weezing", "Rhyhorn", "Rhydon",
        "Chansey", "Tangela", "Kangaskhan", "Horsea", "Seadra", "Goldeen", "Seaking", "Staryu",
        "Starmie", "Mr. Mime", "Scyther", "Jynx", "Electabuzz", "Magmar", "Pinsir", "Tauros",
        "Magikarp", "Gyarados", "Lapras", "Ditto", "Eevee", "Vaporeon", "Jolteon", "Flareon",
        "Porygon", "Omanyte", "Omastar", "Kabuto", "Kabutops", "Aerodactyl", "Snorlax", "Articuno",
        "Zapdos", "Moltres", "Dratini", "Dragonair", "Dragonite", "Mewtwo", "Mew", "Chikorita",
        "Bayleef", "Meganium", "Cyndaquil", "Quilava", "Typhlosion", "Totodile", "Croconaw", "Feraligatr",
        "Sentret", "Furret", "Hoothoot", "Noctowl", "Ledyba", "Ledian", "Spinarak", "Ariados",
        "Crobat", "Chinchou", "Lanturn", "Pichu", "Cleffa", "Igglybuff", "Togepi", "Togetic",
        "Natu", "Xatu", "Mareep", "Flaaffy", "Ampharos", "Bellossom", "Marill", "Azumarill",
        "Sudowoodo", "Politoed", "Hoppip", "Skiploom", "Jumpluff", "Aipom", "Sunkern", "Sunflora",
        "Yanma", "Wooper", "Quagsire", "Espeon", "Umbreon", "Murkrow", "Slowking", "Misdreavus",
        "Unown", "Wobbuffet", "Girafarig", "Pineco", "Forretress", "Dunsparce", "Gligar", "Steelix",
        "Snubbull", "Granbull", "Qwilfish", "Scizor", "Shuckle", "Heracross", "Sneasel", "Teddiursa",
        "Ursaring", "Slugma", "Magcargo", "Swinub", "Piloswine", "Corsola", "Remoraid", "Octillery",
        "Delibird", "Mantine", "Skarmory", "Houndour", "Houndoom", "Kingdra", "Phanpy", "Donphan",
        "Porygon2", "Stantler", "Smeargle", "Tyrogue", "Hitmontop", "Smoochum", "Elekid", "Magby",
        "Miltank", "Blissey", "Raikou", "Entei", "Suicune", "Larvitar", "Pupitar", "Tyranitar",
        "Lugia", "Ho-Oh", "Celebi", "?????", "Egg", "?????", "?????", "?????"
    ];

    /// <summary>Gen 3 internal species index 277..411 (SPECIES_TREECKO..SPECIES_CHIMECHO).</summary>
    private static readonly string[] Gen3Hoenn =
    [
        "Treecko", "Grovyle", "Sceptile", "Torchic", "Combusken", "Blaziken", "Mudkip", "Marshtomp",
        "Swampert", "Poochyena", "Mightyena", "Zigzagoon", "Linoone", "Wurmple", "Silcoon", "Beautifly",
        "Cascoon", "Dustox", "Lotad", "Lombre", "Ludicolo", "Seedot", "Nuzleaf", "Shiftry",
        "Nincada", "Ninjask", "Shedinja", "Taillow", "Swellow", "Shroomish", "Breloom", "Spinda",
        "Wingull", "Pelipper", "Surskit", "Masquerain", "Wailmer", "Wailord", "Skitty", "Delcatty",
        "Kecleon", "Baltoy", "Claydol", "Nosepass", "Torkoal", "Sableye", "Barboach", "Whiscash",
        "Luvdisc", "Corphish", "Crawdaunt", "Feebas", "Milotic", "Carvanha", "Sharpedo", "Trapinch",
        "Vibrava", "Flygon", "Makuhita", "Hariyama", "Electrike", "Manectric", "Numel", "Camerupt",
        "Spheal", "Sealeo", "Walrein", "Cacnea", "Cacturne", "Snorunt", "Glalie", "Lunatone",
        "Solrock", "Azurill", "Spoink", "Grumpig", "Plusle", "Minun", "Mawile", "Meditite",
        "Medicham", "Swablu", "Altaria", "Wynaut", "Duskull", "Dusclops", "Roselia", "Slakoth",
        "Vigoroth", "Slaking", "Gulpin", "Swalot", "Tropius", "Whismur", "Loudred", "Exploud",
        "Clamperl", "Huntail", "Gorebyss", "Absol", "Shuppet", "Banette", "Seviper", "Zangoose",
        "Relicanth", "Aron", "Lairon", "Aggron", "Castform", "Volbeat", "Illumise", "Lileep",
        "Cradily", "Anorith", "Armaldo", "Ralts", "Kirlia", "Gardevoir", "Bagon", "Shelgon",
        "Salamence", "Beldum", "Metang", "Metagross", "Regirock", "Regice", "Registeel", "Kyogre",
        "Groudon", "Rayquaza", "Latias", "Latios", "Jirachi", "Deoxys", "Chimecho"
    ];

    private const int Gen3Celebi = 251, Gen3FirstHoenn = 277, Gen3Chimecho = 411, Gen3Egg = 412;

    public static string Name(int generation, int species)
    {
        if (generation == 3)
        {
            return species switch
            {
                >= 1 and <= Gen3Celebi => Gen2[species - 1],
                > Gen3Celebi and < Gen3FirstHoenn => "?",
                >= Gen3FirstHoenn and <= Gen3Chimecho => Gen3Hoenn[species - Gen3FirstHoenn],
                Gen3Egg => "Egg",
                _ => $"#{species}",
            };
        }
        var table = generation == 1 ? Gen1 : Gen2;
        return species >= 1 && species <= table.Length ? table[species - 1] : $"#{species}";
    }
}
