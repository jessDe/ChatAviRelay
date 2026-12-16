namespace ChatAvi;

[Flags]
internal enum AlertOutput { Off = 0, Message = 1, Particles = 2, Both = Message | Particles }

internal sealed record AlertSettings(
    AlertOutput Bits = AlertOutput.Both,
    AlertOutput Sub = AlertOutput.Both,
    AlertOutput Resub = AlertOutput.Both,
    AlertOutput Gift = AlertOutput.Both,
    AlertOutput Bundle = AlertOutput.Both)
{
    public AlertOutput For(SupportBurst kind) => kind switch
    {
        SupportBurst.None => AlertOutput.Message,
        SupportBurst.Sub => Sub,
        SupportBurst.Resub => Resub,
        SupportBurst.Gift => Gift,
        SupportBurst.Bundle => Bundle,
        _ => Bits
    };
}
