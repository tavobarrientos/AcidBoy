namespace AcidBoy.Core.Link;

/// <summary>
/// The other end of the link cable, as seen by one console's <see cref="Serial"/> port.
/// </summary>
public interface ISerialLink
{
    /// <summary>
    /// This console started a transfer with its own clock (it is the master) and is shifting out
    /// <paramref name="data"/>. The link must deliver it to the partner
    /// (<see cref="Serial.ReceiveFromMaster"/>) and hand the partner's byte back through
    /// <see cref="Serial.SetReply"/>, immediately or later.
    /// </summary>
    void TransferStarted(byte data);
}
