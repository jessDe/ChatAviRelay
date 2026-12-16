using System.Text.Json;
using NUnit.Framework;

namespace ChatAvi;

public class AlertSettingsTests
{
    [Test]
    public void MissingOptionsKeepBothOutputsAndNormalMessagesAreUnaffected()
    {
        var defaults = JsonSerializer.Deserialize<AlertSettings>("{}")!;
        foreach (var kind in Enum.GetValues<SupportBurst>())
            Assert.That(defaults.For(kind), Is.EqualTo(kind == SupportBurst.None ? AlertOutput.Message : AlertOutput.Both));
    }

    [Test]
    public void ChoicesPersistIndependentlyAndApplyToAllCheerTiers()
    {
        var saved = new AlertSettings(AlertOutput.Particles, AlertOutput.Message, AlertOutput.Off,
            AlertOutput.Both, AlertOutput.Message);
        var read = JsonSerializer.Deserialize<AlertSettings>(JsonSerializer.Serialize(saved))!;
        foreach (int amount in new[]{1,100,1000,5000,10000,100000})
            Assert.That(read.For(TwitchSupport.Gem(amount)), Is.EqualTo(AlertOutput.Particles));
        Assert.That(read.For(SupportBurst.Sub), Is.EqualTo(AlertOutput.Message));
        Assert.That(read.For(SupportBurst.Resub), Is.EqualTo(AlertOutput.Off));
        Assert.That(read.For(SupportBurst.Gift), Is.EqualTo(AlertOutput.Both));
        Assert.That(read.For(SupportBurst.Bundle), Is.EqualTo(AlertOutput.Message));
        Assert.That(read.For(SupportBurst.None), Is.EqualTo(AlertOutput.Message));
    }
}
