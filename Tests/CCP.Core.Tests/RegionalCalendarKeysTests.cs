using System;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.AIService;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>Review finding TM1 (row B37): date keys and server dates read the Gregorian calendar whatever the PC's
/// regional calendar is. Each test runs under th-TH (Thai Buddhist calendar, year 2569 in 2026).</summary>
public class RegionalCalendarKeysTests
{
    private static T UnderThai<T>(Func<T> body)
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("th-TH");
            // The premise: on this culture a plain format really writes another year.
            Assert.NotEqual("2026", new DateTime(2026, 12, 17).ToString("yyyy"));
            return body();
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public Uri? Seen;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"entries\":[]}") });
        }
    }

    [Fact]
    public async Task TheMonthlyLeaderboardAsksForTheGregorianMonth()
    {
        var handler = new CaptureHandler();
        var client = new LeaderboardClient(handler);
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("th-TH");
            await client.FetchAsync<LeaderboardEntryData>("monthly", null, new DateTime(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc));
        }
        finally { CultureInfo.CurrentCulture = before; }
        Assert.Contains("season=2026-12&", handler.Seen!.ToString());
    }

    [Fact]
    public void TheDailyFreePickIsTheSameOnAThaiPc()
    {
        var day = new DateTime(2026, 12, 17);
        var gregorian = new DailyFreeService(fetchOverride: false).SeededKeyFor(day);
        var thai = UnderThai(() => new DailyFreeService(fetchOverride: false).SeededKeyFor(day));
        Assert.Equal(gregorian, thai);

        var stamp = UnderThai(() => (string)typeof(DailyFreeService)
            .GetMethod("LocalDateStamp", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, null)!);
        Assert.StartsWith(DateTime.Now.Year.ToString(CultureInfo.InvariantCulture) + "-", stamp);
    }

    [Fact]
    public void TheSeasonKeysAreGregorian()
    {
        Assert.Equal("2026-12", UnderThai(() => EnhancementAnalytics.CurrentSeasonKey(null, new DateTime(2026, 12, 17))));
        Assert.Equal("2026-12", UnderThai(() => SeasonNumbering.Previous("2027-01")));
    }

    [Fact]
    public void AServerResetTimeReadsAsGregorian()
    {
        var now = new DateTimeOffset(2026, 12, 17, 20, 0, 0, TimeSpan.Zero);
        var quota = new CompanionQuota();
        UnderThai(() => { quota.Update("a", "a", 7, "2026-12-18T00:00:00Z"); return 0; });
        Assert.Equal(7, quota.Remaining("a", now));
    }

    [Theory]
    [InlineData("2569-12")]
    [InlineData("1448-06")]
    public void AStoredKeyFromAnotherCalendarStillRollsOver(string stored)
    {
        var s = new AppSettings { CurrentSeason = "2026-12", SeasonStatsSeason = stored, SeasonSessionsStarted = 3 };
        SeasonRecapSnapshot? saved = null;
        var snap = SeasonRollover.CaptureAndRollover(s, "2026-12", x => { saved = x; return true; });
        Assert.NotNull(snap);
        Assert.Equal("2026-11", saved!.SeasonKey);
        Assert.Equal(3, saved.SessionCount);
        Assert.Equal("2026-12", s.SeasonStatsSeason);
        Assert.Equal(0, s.SeasonSessionsStarted);
    }

    [Fact]
    public void AnOrdinaryStoredKeyBehavesAsBefore()
    {
        var s = new AppSettings { CurrentSeason = "2026-12", SeasonStatsSeason = "2026-10", SeasonSessionsStarted = 3 };
        SeasonRecapSnapshot? saved = null;
        Assert.NotNull(SeasonRollover.CaptureAndRollover(s, "2026-12", x => { saved = x; return true; }));
        Assert.Equal("2026-10", saved!.SeasonKey);
        Assert.Equal("2026-12", s.SeasonStatsSeason);
    }

    [Theory]
    [InlineData("2026-12", true)]
    [InlineData("2027-01", true)]
    [InlineData("2020-01", true)]
    [InlineData("2028-01", false)]
    [InlineData("2019-12", false)]
    [InlineData("2569-12", false)]
    [InlineData("1448-06", false)]
    public void APlausibleKeyLiesBetween2020AndNextYear(string key, bool plausible) =>
        Assert.Equal(plausible, SeasonRollover.IsPlausibleKey(key, new DateTime(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc)));

    // Row B235: the local day keys a build stores are Gregorian on a Thai PC.
    [Fact]
    public void TheStoredDayKeysAreGregorian()
    {
        var day = new DateTime(2026, 12, 17, 10, 0, 0);
        Assert.Equal("2026-12-17", UnderThai(() => KeywordTriggerChasterCap.DayKey(day)));
        var s = new AppSettings();
        UnderThai(() => AmbientBubbleXp.Take(s, 10));
        Assert.StartsWith(DateTime.Now.Year.ToString(CultureInfo.InvariantCulture) + "-", s.AmbientBubbleXpDayKey);
    }

    // Row B235: a cap file an older build wrote today in the Thai form still counts as today, so the update never
    // reopens a used-up trigger onto the member's real lock, and another trigger's record does not prune it.
    [Fact]
    public void AChasterCapRowStoredTodayInTheOldFormStillCounts()
    {
        var now = new DateTime(2026, 12, 17, 10, 0, 0);
        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ccp-b235-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(dir);
        try
        {
            var path = System.IO.Path.Combine(dir, "cap.json");
            UnderThai(() =>
            {
                var thaiToday = now.ToString("yyyy-MM-dd");   // what an older build stored on this PC
                System.IO.File.WriteAllText(path, "{\"a\":{\"day\":\"" + thaiToday + "\",\"fires\":3,\"seconds\":180}}");
                var cap = KeywordTriggerChasterCap.Load(path);
                Assert.Equal(0, cap.Allowance("a", 60, now));
                cap.Record("b", 60, now);
                Assert.Equal(0, cap.Allowance("a", 60, now));
                Assert.Equal(60, cap.Allowance("b", 60, now));
                return 0;
            });
        }
        finally { try { System.IO.Directory.Delete(dir, true); } catch { } }
    }

    // A probe, not a fix: ModerationCounter parses its own "o" stamps with RoundtripKind and no culture.
    [Fact]
    public void ARoundTripStampReadsAsGregorianOnAThaiPc()
    {
        var parsed = UnderThai(() => DateTime.TryParse("2026-12-17T10:00:00.0000000Z", null,
            DateTimeStyles.RoundtripKind, out var ts) ? ts : DateTime.MinValue);
        Assert.Equal(2026, parsed.ToUniversalTime().Year);
    }
}
