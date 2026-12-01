namespace AcidBoy.Core.Sgb;

/// <summary>Super Game Boy command codes (bits 3-7 of the first packet byte).</summary>
public enum SgbCommand : byte
{
    Pal01 = 0x00,
    Pal23 = 0x01,
    Pal03 = 0x02,
    Pal12 = 0x03,
    AttrBlk = 0x04,
    AttrLin = 0x05,
    AttrDiv = 0x06,
    AttrChr = 0x07,
    Sound = 0x08,
    SouTrn = 0x09,
    PalSet = 0x0A,
    PalTrn = 0x0B,
    AtrcEn = 0x0C,
    TestEn = 0x0D,
    IconEn = 0x0E,
    DataSnd = 0x0F,
    DataTrn = 0x10,
    MltReq = 0x11,
    Jump = 0x12,
    ChrTrn = 0x13,
    PctTrn = 0x14,
    AttrTrn = 0x15,
    AttrSet = 0x16,
    MaskEn = 0x17,
    ObjTrn = 0x18,
    PalPri = 0x19,
}

/// <summary>MASK_EN screen modes.</summary>
public enum SgbMask
{
    /// <summary>Normal display.</summary>
    None = 0,
    /// <summary>Keep showing the last frame (used while the game uploads data through VRAM).</summary>
    Freeze = 1,
    /// <summary>Black screen.</summary>
    Black = 2,
    /// <summary>Screen filled with color 0.</summary>
    Color0 = 3,
}
