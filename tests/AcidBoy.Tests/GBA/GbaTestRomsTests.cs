using System.Buffers.Binary;
using AcidBoy.GBA;

namespace AcidBoy.Tests.GBA;

public class GbaTestRomsTests
{
    private const string NeedsCartridge = "Needs GbaCartridge.HasValidHeader and Load (task T2); remove the Skip once it is merged.";

    [Fact]
    public void The_Header_Branches_To_0xC0_And_Holds_The_Title_And_Fixed_Value()
    {
        var rom = GbaTestRoms.Create(title: "HELLO");

        Assert.Equal(0x400, rom.Length);
        Assert.Equal(0xEA00002Eu, BinaryPrimitives.ReadUInt32LittleEndian(rom));
        Assert.Equal("HELLO\0\0\0\0\0\0\0"u8.ToArray(), rom.AsSpan(0xA0, 12).ToArray());
        Assert.Equal(0x96, rom[0xB2]);
    }

    [Fact]
    public void The_Logo_Area_Stays_Empty()
    {
        var rom = GbaTestRoms.Create();

        Assert.All(rom.AsSpan(0x04, 0xA0 - 0x04).ToArray(), b => Assert.Equal(0, b));
    }

    [Theory]
    [InlineData("TESTROM")]
    [InlineData("")]
    [InlineData("TWELVE CHARS")]
    public void The_Complement_Makes_The_Header_Sum_Check_Out(string title)
    {
        var rom = GbaTestRoms.Create(title: title);

        int sum = 0;
        for (int i = 0xA0; i <= 0xBD; i++) sum += rom[i];
        Assert.Equal(0, (sum + 0x19) & 0xFF);
    }

    [Fact]
    public void Arm_Words_Start_At_0xC0()
    {
        var rom = GbaTestRoms.Create(armWords: [0xE3A00001, GbaTestRoms.ArmBranchToSelf]);

        Assert.Equal(0xE3A00001u, BinaryPrimitives.ReadUInt32LittleEndian(rom.AsSpan(0xC0)));
        Assert.Equal(0xEAFFFFFEu, BinaryPrimitives.ReadUInt32LittleEndian(rom.AsSpan(0xC4)));
    }

    [Fact]
    public void Thumb_Code_Follows_An_Arm_Stub_That_Switches_To_Thumb()
    {
        var rom = GbaTestRoms.Create(thumbHalfwords: [0x2001, GbaTestRoms.ThumbBranchToSelf]);

        // add r0, pc, #1 at 0xC0 reads PC as 0x080000C8, so bx r0 enters Thumb state there.
        Assert.Equal(0xE28F0001u, BinaryPrimitives.ReadUInt32LittleEndian(rom.AsSpan(0xC0)));
        Assert.Equal(0xE12FFF10u, BinaryPrimitives.ReadUInt32LittleEndian(rom.AsSpan(0xC4)));
        Assert.Equal(0x080000C8u, GbaTestRoms.ThumbCodeAddress);
        Assert.Equal((ushort)0x2001, BinaryPrimitives.ReadUInt16LittleEndian(rom.AsSpan(0xC8)));
        Assert.Equal((ushort)0xE7FE, BinaryPrimitives.ReadUInt16LittleEndian(rom.AsSpan(0xCA)));
    }

    [Fact]
    public void Bad_Arguments_Are_Refused()
    {
        Assert.Throws<ArgumentException>(() => GbaTestRoms.Create(armWords: [0], thumbHalfwords: [0]));
        Assert.Throws<ArgumentException>(() => GbaTestRoms.Create(title: "THIRTEEN CHAR"));
        Assert.Throws<ArgumentOutOfRangeException>(() => GbaTestRoms.Create(armWords: new uint[0x100], size: 0x100));
    }

    [Fact(Skip = NeedsCartridge)]
    public void The_Cartridge_Accepts_The_Header()
    {
        Assert.True(GbaCartridge.HasValidHeader(GbaTestRoms.Create()));
        Assert.True(new GbaCore().Recognizes(GbaTestRoms.Create(armWords: [GbaTestRoms.ArmBranchToSelf])));
    }

    [Fact(Skip = NeedsCartridge)]
    public void The_Cartridge_Refuses_A_Wrong_Complement_Or_Fixed_Value()
    {
        var badComplement = GbaTestRoms.Create();
        badComplement[GbaTestRoms.ComplementOffset]++;
        var badFixed = GbaTestRoms.Create();
        badFixed[GbaTestRoms.FixedValueOffset] = 0;

        Assert.False(GbaCartridge.HasValidHeader(badComplement));
        Assert.False(GbaCartridge.HasValidHeader(badFixed));
        Assert.False(GbaCartridge.HasValidHeader(GbaTestRoms.Create().AsSpan(0, 0xBF)));
    }

    [Fact(Skip = NeedsCartridge)]
    public void The_Experimental_Factory_Loads_A_Gba_Rom_With_The_Gba_Core()
    {
        var (core, media) = Emulators.WithExperimental.Load(GbaTestRoms.Create(title: "TESTROM"));

        Assert.IsType<GbaCore>(core);
        Assert.Equal("TESTROM", media.Title);
    }

    [Fact]
    public void The_Default_Factory_Still_Refuses_A_Gba_Rom()
    {
        var error = Assert.Throws<NotSupportedException>(() => Emulators.Default.Load(GbaTestRoms.Create()));
        Assert.Contains("Not a Game Boy ROM", error.Message);
    }
}
