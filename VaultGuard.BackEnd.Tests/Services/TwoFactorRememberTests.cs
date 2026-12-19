using NUnit.Framework;
using VaultGuard.Services.Security;

namespace VaultGuard.BackEnd.Tests.Services;

[TestFixture]
public class TwoFactorRememberTests
{
    private static readonly DateTime T0 = new(2026, 12, 19, 9, 0, 0, DateTimeKind.Utc);

    private static (TwoFactorTrust trust, Func<DateTime, DateTime> setNow, Action<int> setMinutes) Make(int minutes)
    {
        var now = T0; var mins = minutes;
        var trust = new TwoFactorTrust(new MemoryTwoFactorTrustStore(), () => mins, () => now);
        return (trust, t => now = t, m => mins = m);
    }

    [Test]
    public void EveryTime_NeverSkipsTheCode()
    {
        var (trust, _, _) = Make(TwoFactorRemember.EveryTime);
        trust.Remember("u1");
        Assert.That(trust.IsTrusted("u1"), Is.False);
    }

    [TestCase(30)]
    [TestCase(60)]
    public void Timed_SkipsWithinTheWindowOnly(int minutes)
    {
        var (trust, setNow, _) = Make(minutes);
        Assert.That(trust.IsTrusted("u1"), Is.False, "nothing remembered yet");
        trust.Remember("u1");
        setNow(T0.AddMinutes(minutes - 1));
        Assert.That(trust.IsTrusted("u1"), Is.True);
        Assert.That(trust.IsTrusted("u2"), Is.False, "other users aren't covered");
        setNow(T0.AddMinutes(minutes));
        Assert.That(trust.IsTrusted("u1"), Is.False);
    }

    [Test]
    public void UntilSignOut_LastsAsLongAsTheStore()
    {
        var (trust, setNow, _) = Make(TwoFactorRemember.UntilSignOut);
        trust.Remember("u1");
        setNow(T0.AddDays(3));
        Assert.That(trust.IsTrusted("u1"), Is.True);
        trust.Forget("u1");
        Assert.That(trust.IsTrusted("u1"), Is.False);
    }

    [Test]
    public void ShorteningOrTurningOff_AppliesAtOnce()
    {
        var (trust, setNow, setMinutes) = Make(60);
        trust.Remember("u1");
        setNow(T0.AddMinutes(45));
        Assert.That(trust.IsTrusted("u1"), Is.True);
        setMinutes(30);
        Assert.That(trust.IsTrusted("u1"), Is.False);
        setMinutes(TwoFactorRemember.EveryTime);
        setNow(T0.AddMinutes(1));
        Assert.That(trust.IsTrusted("u1"), Is.False);
    }

    [Test]
    public void FutureOrGarbageValues_AreNotTrusted()
    {
        var store = new MemoryTwoFactorTrustStore();
        var trust = new TwoFactorTrust(store, () => TwoFactorRemember.UntilSignOut, () => T0);
        store.Set("u1", T0.AddHours(2).Ticks.ToString());
        Assert.That(trust.IsTrusted("u1"), Is.False, "clock moved back / forged");
        store.Set("u1", "not-a-number");
        Assert.That(trust.IsTrusted("u1"), Is.False);
        store.Set("u1", "-5");
        Assert.That(trust.IsTrusted("u1"), Is.False);
        Assert.That(trust.IsTrusted(null), Is.False);
    }

    [Test]
    public void Policy_CapsTheChoice()
    {
        var p30 = new VaultGuardPolicy(null, null, false, 30);
        Assert.That(TwoFactorRemember.Resolve(60, p30), Is.EqualTo(30));
        Assert.That(TwoFactorRemember.Resolve(TwoFactorRemember.UntilSignOut, p30), Is.EqualTo(30));
        Assert.That(TwoFactorRemember.Resolve(0, p30), Is.EqualTo(0));
        Assert.That(TwoFactorRemember.Resolve(TwoFactorRemember.UntilSignOut, new VaultGuardPolicy(null, null, false, 0)), Is.EqualTo(0));
        Assert.That(TwoFactorRemember.Resolve(TwoFactorRemember.UntilSignOut, VaultGuardPolicy.None), Is.EqualTo(TwoFactorRemember.UntilSignOut));
        Assert.That(TwoFactorRemember.ChoicesFor(p30), Is.EqualTo(new[] { 0, 30 }));
        Assert.That(TwoFactorRemember.ChoicesFor(null), Is.EqualTo(TwoFactorRemember.Choices));
        Assert.That(TwoFactorRemember.Sanitize(-7), Is.EqualTo(TwoFactorRemember.Default));
        foreach (var c in TwoFactorRemember.Choices) Assert.That(TwoFactorRemember.Describe(c), Is.Not.Empty);
    }
}
