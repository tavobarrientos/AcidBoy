using AcidBoy.Core;

namespace AcidBoy.Online.Games;

/// <summary>
/// Where Pokémon Emerald (English, game code BPEE) keeps the link state. RAM addresses come from pret/pokeemerald's
/// <c>pokeemerald.sym</c> (its <c>symbols</c> branch); the meaning of each value from the sources named next to it.
/// </summary>
internal static class EmeraldRam
{
    /// <summary>The ROM header's game code: "BPEE" is the English release (other languages move the RAM).</summary>
    public const uint GameCode = 0x080000AC;

    /// <summary><c>gBattleTypeFlags</c> (u32), with the <c>BATTLE_TYPE_*</c> bits of include/constants/battle.h.</summary>
    public const uint BattleTypeFlags = 0x02022FEC;

    /// <summary><c>gBattleOutcome</c> (u8): <c>B_OUTCOME_WON</c> 1, <c>LOST</c> 2, <c>DREW</c> 3, from this side.</summary>
    public const uint BattleOutcome = 0x0202433A;

    /// <summary><c>gPlayerParty</c> and <c>gEnemyParty</c>: six <c>struct Pokemon</c> each (include/pokemon.h).</summary>
    public const uint PlayerParty = 0x020244EC, EnemyParty = 0x02024744;

    public const int PartySize = 6;

    public const uint Link = 1 << 1, LinkInBattle = 1 << 5, Multi = 1 << 6, TowerLinkMulti = 1 << 23,
        Recorded = 1 << 24, RecordedLink = 1 << 25;

    /// <summary><c>BATTLE_TYPE_FRONTIER</c>: Battle Tower (bit 8), Dome, Palace, Arena, Factory, Pike and Pyramid (bits 16-21).</summary>
    public const uint Frontier = 1 << 8 | 0x3F << 16;
}

/// <summary>
/// Reads a party <c>struct Pokemon</c> (100 bytes; include/pokemon.h). The 48 bytes at 0x20 hold four 12-byte
/// substructures, encrypted with personality ^ OT ID and ordered by personality % 24 (src/pokemon.c,
/// <c>GetSubstruct</c> and <c>DecryptBoxMon</c>); the species is the first halfword of substructure 0. The checksum at
/// 0x1C is the sum of the decrypted halfwords (<c>CalculateBoxMonChecksum</c>). The level (0x54) and current HP
/// (0x56) are not encrypted.
/// </summary>
internal static class Gen3Mon
{
    public const int Size = 100, Egg = 412;
    private const int OtIdOffset = 4, FlagsOffset = 0x13, ChecksumOffset = 0x1C, SecureOffset = 0x20,
        LevelOffset = 0x54, HpOffset = 0x56;
    private const byte IsEggFlag = 1 << 2;

    /// <summary>Which of the four slots holds substructure 0, by personality % 24 (the first column of <c>SUBSTRUCT_CASE</c>).</summary>
    private static ReadOnlySpan<byte> GrowthSlot => [0, 0, 0, 0, 0, 0, 1, 1, 2, 3, 2, 3, 1, 1, 2, 3, 2, 3, 1, 1, 2, 3, 2, 3];

    /// <summary>
    /// Decrypts the species (<see cref="Egg"/> for an egg) and reads the level, current HP and the public half of the
    /// OT ID. False for an empty slot or data that fails its checksum (mid-update, or not a Pokémon).
    /// </summary>
    public static bool TryRead(IMemoryInspector memory, uint mon, out int species, out int level, out int hp, out int otId)
    {
        uint personality = Read32(memory, mon), ot = Read32(memory, mon + OtIdOffset);
        uint key = personality ^ ot;
        int growthWord = GrowthSlot[(int)(personality % 24)] * 3;
        ushort sum = 0;
        species = 0;
        for (int i = 0; i < 12; i++)
        {
            uint word = Read32(memory, mon + SecureOffset + (uint)i * 4) ^ key;
            sum += (ushort)((ushort)word + (ushort)(word >> 16));
            if (i == growthWord) species = (int)(word & 0xFFFF);
        }
        bool valid = species != 0 && sum == (memory.Peek(mon + ChecksumOffset) | memory.Peek(mon + ChecksumOffset + 1) << 8);
        if ((memory.Peek(mon + FlagsOffset) & IsEggFlag) != 0) species = Egg;
        level = memory.Peek(mon + LevelOffset);
        hp = memory.Peek(mon + HpOffset) | memory.Peek(mon + HpOffset + 1) << 8;
        otId = (int)(ot & 0xFFFF);
        return valid;
    }

    public static uint Read32(IMemoryInspector memory, uint address) =>
        (uint)(memory.Peek(address) | memory.Peek(address + 1) << 8 | memory.Peek(address + 2) << 16 | memory.Peek(address + 3) << 24);
}

/// <summary>
/// Detects finished link battles in Pokémon Emerald (English), like <see cref="PokemonTracker"/> does for Gen 1 and 2.
/// <para>
/// <b>Battles:</b> <c>BATTLE_TYPE_LINK_IN_BATTLE</c> is set when a link battle starts, once both parties have been
/// exchanged (src/battle_main.c, <c>CB2_HandleStartBattle</c>), and cleared when it ends
/// (<c>CB2_InitEndLinkBattle</c>), while <c>gBattleOutcome</c> still holds the result. Multi, Frontier and recorded
/// battles are ignored. The leads are each party's first Pokémon able to battle (not an egg, HP left).
/// </para>
/// </summary>
internal sealed class PokemonGen3Tracker(bool isHost) : GameResultTracker(isHost)
{
    private const uint Ignored = EmeraldRam.Multi | EmeraldRam.TowerLinkMulti | EmeraldRam.Frontier | EmeraldRam.Recorded
        | EmeraldRam.RecordedLink;

    private bool? _isEnglishEmerald;
    private bool _wasInBattle;
    private BattleLeads? _leads;
    private int _myWins, _theirWins;

    public override string GameKey => GameKeys.PokemonGen3;

    /// <summary>Emerald by its title; <see cref="Update(IMemoryInspector)"/> then checks the game code for the English release.</summary>
    public static bool Recognizes(IGameMedia media) => media.Platform == GamePlatform.GameBoyAdvance && media.Title == "POKEMON EMER";

    private static string Name(int species) => PokemonNames.Name(3, species);

    protected override void Update(IMemoryInspector memory)
    {
        _isEnglishEmerald ??= memory.Peek(EmeraldRam.GameCode) == 'B' && memory.Peek(EmeraldRam.GameCode + 1) == 'P'
            && memory.Peek(EmeraldRam.GameCode + 2) == 'E' && memory.Peek(EmeraldRam.GameCode + 3) == 'E';
        if (_isEnglishEmerald == false) return;
        UpdateBattle(memory);
    }

    private void UpdateBattle(IMemoryInspector memory)
    {
        uint flags = Gen3Mon.Read32(memory, EmeraldRam.BattleTypeFlags);
        bool inBattle = (flags & (EmeraldRam.Link | EmeraldRam.LinkInBattle)) == (EmeraldRam.Link | EmeraldRam.LinkInBattle)
            && (flags & Ignored) == 0;
        if (inBattle && !_wasInBattle)
        {
            _leads = null;
            if (Lead(memory, EmeraldRam.PlayerParty) is { } mine && Lead(memory, EmeraldRam.EnemyParty) is { } theirs)
            {
                var (host, guest) = Sides(mine, theirs);
                _leads = new BattleLeads(new LeadMon(host), new LeadMon(guest));
            }
        }
        if (_wasInBattle && !inBattle)
        {
            int outcome = memory.Peek(EmeraldRam.BattleOutcome) & 0x7F; // bit 7 is B_OUTCOME_LINK_BATTLE_RAN
            bool? iWon = outcome switch { 1 => true, 2 => false, _ => null };
            if (outcome is >= 1 and <= 3)
            {
                if (iWon == true) _myWins++;
                else if (iWon == false) _theirWins++;
                ReportRound(iWon, _myWins, _theirWins, _leads);
            }
            _leads = null;
        }
        _wasInBattle = inBattle;
    }

    /// <summary>The name of the party's first Pokémon able to battle, or null if the party can't be read.</summary>
    private static string? Lead(IMemoryInspector memory, uint party)
    {
        for (uint slot = 0; slot < EmeraldRam.PartySize; slot++)
        {
            if (!Gen3Mon.TryRead(memory, party + slot * Gen3Mon.Size, out int species, out _, out int hp, out _)) return null;
            if (species != Gen3Mon.Egg && hp > 0) return Name(species);
        }
        return null;
    }
}
