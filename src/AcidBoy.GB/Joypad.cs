using AcidBoy.Core;

namespace AcidBoy.GB;

/// <summary>
/// The P1/JOYP register at 0xFF00. Supports up to four controllers for the Super Game Boy's
/// multi-player mode; on every other model only player 0 is ever read.
/// </summary>
public sealed class Joypad
{
    public const int MaxPlayers = 4;

    private readonly Interrupts _interrupts;
    private readonly bool[,] _pressed = new bool[MaxPlayers, 8];
    private byte _select = 0x30;

    public Joypad(Interrupts interrupts) => _interrupts = interrupts;

    /// <summary>Number of controllers being polled (1, 2, 3 or 4). Set by the SGB MLT_REQ command.</summary>
    public int PlayerCount { get; private set; } = 1;

    /// <summary>The controller currently visible through P1.</summary>
    public int CurrentPlayer { get; private set; }

    /// <summary>Called with the select bits (P14/P15, 0x00-0x30) after every P1 write. Used by the SGB.</summary>
    internal Action<int>? SelectWritten { get; set; }

    public bool AnyPressed
    {
        get
        {
            foreach (bool pressed in _pressed)
                if (pressed) return true;
            return false;
        }
    }

    public void SetButton(Button button, bool pressed) => SetButton(0, button, pressed);

    public void SetButton(int player, Button button, bool pressed)
    {
        if ((uint)player >= MaxPlayers)
            throw new ArgumentOutOfRangeException(nameof(player));
        if ((uint)button >= Buttons.GameBoyCount) return; // L and R: the Game Boy has no such buttons

        int index = (int)button;
        if (pressed && !_pressed[player, index])
            _interrupts.Request(InterruptFlags.Joypad);
        _pressed[player, index] = pressed;
    }

    /// <summary>
    /// Saves the select bits, the SGB multi-player state and (version 2) the buttons held, one byte per controller. The
    /// host sets the buttons again before the next frame, but a press raises the joypad interrupt only when it changes
    /// what is held, so a console loaded from a state must start from the same buttons to raise the same interrupts as
    /// the original (a mirrored link's copy).
    /// </summary>
    internal void Save(StateWriter w)
    {
        w.BeginChunk("JOYP", 2);
        w.Write(_select);
        w.Write(PlayerCount);
        w.Write(CurrentPlayer);
        for (int player = 0; player < MaxPlayers; player++)
        {
            int held = 0;
            for (int i = 0; i < 8; i++)
                if (_pressed[player, i]) held |= 1 << i;
            w.Write((byte)held);
        }
        w.EndChunk();
    }

    /// <summary>A version 1 state keeps the buttons the host holds. Loading raises no interrupt.</summary>
    internal void Load(StateReader r)
    {
        ushort version = r.OpenChunk("JOYP", 2);
        _select = (byte)(r.ReadByte() & 0x30);
        PlayerCount = Math.Clamp(r.ReadInt32(), 1, MaxPlayers);
        CurrentPlayer = Math.Clamp(r.ReadInt32(), 0, PlayerCount - 1);
        if (version >= 2)
            for (int player = 0; player < MaxPlayers; player++)
            {
                byte held = r.ReadByte();
                for (int i = 0; i < 8; i++) _pressed[player, i] = (held & 1 << i) != 0;
            }
        r.EndChunk();
    }

    internal void SetPlayerCount(int count)
    {
        PlayerCount = Math.Clamp(count, 1, MaxPlayers);
        CurrentPlayer = 0;
    }

    public byte Read()
    {
        int low = 0x0F;
        if ((_select & 0x30) == 0x30)
        {
            // Nothing selected: the SGB reports the current controller ID (0xF = player 1).
            low = 0x0F - CurrentPlayer;
        }
        else
        {
            int player = CurrentPlayer;
            if ((_select & 0x10) == 0) // direction keys selected
            {
                for (int i = 0; i < 4; i++)
                    if (_pressed[player, i]) low &= ~(1 << i);
            }
            if ((_select & 0x20) == 0) // action buttons selected
            {
                for (int i = 0; i < 4; i++)
                    if (_pressed[player, 4 + i]) low &= ~(1 << i);
            }
        }
        return (byte)(0xC0 | _select | low);
    }

    public void Write(byte value)
    {
        int previous = _select;
        _select = (byte)(value & 0x30);

        // In multi-player mode the next controller is selected when P15 goes from low to high.
        if (PlayerCount > 1 && (previous & 0x20) == 0 && (_select & 0x20) != 0)
            CurrentPlayer = (CurrentPlayer + 1) % PlayerCount;

        SelectWritten?.Invoke(_select);
    }
}
