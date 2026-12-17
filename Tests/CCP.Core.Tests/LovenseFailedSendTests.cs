using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Haptics;
using ConditioningControlPanel.Services.Haptics.Core;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// Review Y1 (row B25): a Lovense level send that timed out or failed left the provider's note of the toy's level
/// unchanged, so the zero that followed was dropped as "already 0" and the toy kept buzzing. A failed send now marks
/// what it tried as unknown, so the next command, a zero included, really goes out; nothing is resent on its own.
/// A stand-in HTTP handler, no network and no toy.
/// </summary>
public sealed class LovenseFailedSendTests
{
    private const string Base = "http://lovense.invalid:20010";
    private const string Toys = "{\"code\":200,\"type\":\"ok\",\"data\":{\"toys\":{\"t1\":{\"id\":\"t1\",\"name\":\"lush\",\"status\":\"1\",\"shortFunctionNames\":[\"v\"]}}}}";

    /// <summary>Records every command; a command whose action matches <see cref="Fail"/> hangs until its own
    /// time limit (a timeout) or throws (a refused connection).</summary>
    private sealed class FakeLan : HttpMessageHandler
    {
        public readonly List<string> Sent = new();
        public Func<string, bool> Fail = _ => false;
        public bool Hang;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var body = await r.Content!.ReadAsStringAsync(ct);
            lock (Sent) Sent.Add(body);
            if (Fail(body))
            {
                if (Hang) await Task.Delay(Timeout.Infinite, ct);
                throw new HttpRequestException("refused");
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"code\":200,\"type\":\"ok\"}") };
        }
    }

    private static Task Level(LovenseProviderV2 p, double v) =>
        p.SetOutputsAsync("t1", new[] { new ActuatorOutput(ActuatorType.Vibrate, 0, v) }, CancellationToken.None);

    private static int Zeros(FakeLan lan) { lock (lan.Sent) return lan.Sent.Count(b => b.Contains("Vibrate:0")); }

    [Theory]
    [InlineData(true)]    // the level send times out (the provider's own 4 s limit)
    [InlineData(false)]   // the level send fails at once
    public async Task A_zero_after_a_failed_level_is_really_sent(bool hang)
    {
        var lan = new FakeLan { Hang = hang };
        using var p = new LovenseProviderV2(lan);
        p.SeedConnectedForTests(Base, Toys);

        await Level(p, 0);
        Assert.Equal(1, Zeros(lan));

        lan.Fail = b => b.Contains("Vibrate:") && !b.Contains("Vibrate:0");
        await Level(p, 0.6);
        Assert.Equal(2, lan.Sent.Count);   // tried once, failed or timed out; nothing resent on its own

        lan.Fail = _ => false;
        await Level(p, 0);
        Assert.Equal(2, Zeros(lan));       // the zero went out, never dropped as "already 0"

        await Level(p, 0);
        Assert.Equal(2, Zeros(lan));       // and once it is delivered it dedupes again: no resend loop
        Assert.Equal(3, lan.Sent.Count);
    }

    [Fact]
    public async Task A_delivered_level_still_dedupes()
    {
        var lan = new FakeLan();
        using var p = new LovenseProviderV2(lan);
        p.SeedConnectedForTests(Base, Toys);
        await Level(p, 0.5);
        await Level(p, 0.5);
        Assert.Single(lan.Sent);
    }
}
