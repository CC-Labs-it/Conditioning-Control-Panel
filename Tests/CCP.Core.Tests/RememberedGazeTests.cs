using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using CCP.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Services.Webcam;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>The gaze dot that remembers its person, on eyes that never existed. The memory file lands in this
/// assembly's CCP_USERDATA_DIR sandbox (RoadmapTestProfile).</summary>
public sealed class RememberedGazeTests : IDisposable
{
    private readonly RememberedGaze _gaze = new();
    private readonly MadeUpEyes _eyes = new();
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

    public RememberedGazeTests() => GazeMemoryFile.DeleteAll();
    public void Dispose() { _gaze.WaitUntilIdle(Long); GazeMemoryFile.DeleteAll(); }

    private static string[] Files() => Directory.Exists(CorePaths.UserData) ? Directory.GetFiles(CorePaths.UserData, GazeMemoryFile.Pattern) : Array.Empty<string>();

    /// <summary>How far off the dot rests, in cm, on places nobody taught it.</summary>
    /// <param name="aside">Where the dot is expected, beside the place looked at (cm to the right).</param>
    private static double Off(RememberedGaze gaze, MadeUpEyes eyes, double headX = 0, double turned = 0, double aside = 0)
    {
        var r = new Random(9); double sum = 0; const int Places = 25; double at = 5000;
        for (int p = 0; p < Places; p++, at += 10)
        {
            double x = MadeUpEyes.Width * (.08 + .84 * r.NextDouble()), y = MadeUpEyes.Height * (.08 + .84 * r.NextDouble());
            (double X, double Y)? dot = null;
            for (int i = 0; i < 6; i++) dot = gaze.Seen(eyes.Look(x, y, at + i / 30.0, headX, turned));
            Assert.NotNull(dot);
            double expected = Math.Clamp(x + aside / MadeUpEyes.WidthCm * MadeUpEyes.Width, 0, MadeUpEyes.Width);
            sum += Math.Sqrt(Math.Pow((dot.Value.X - expected) / MadeUpEyes.Width * MadeUpEyes.WidthCm, 2) + Math.Pow((dot.Value.Y - y) / MadeUpEyes.Height * MadeUpEyes.HeightCm, 2));
        }
        return sum / Places;
    }

    [Fact]
    public void OneCalibration_ThenItFindsOtherPlaces_AlsoAfterTheHeadMoved()
    {
        _eyes.Teach(_gaze);
        Assert.True(_gaze.Trusted);
        Assert.Equal(16, _gaze.Looks);
        double still = Off(_gaze, _eyes), moved = Off(_gaze, _eyes, headX: 6), turned = Off(_gaze, _eyes, turned: 8);
        Assert.True(still < 2.6 && moved < 3.4 && turned < 3.4, $"cm off: still {still:F2}, moved {moved:F2}, turned {turned:F2}");
    }

    [Fact]
    public void NothingIsShown_BeforeAWholeCalibrationIsKnown()
    {
        _gaze.UseScreen(MadeUpEyes.Screen());
        _gaze.Collecting = true;
        _gaze.Calibrated(_gaze.Judge(_eyes.Dots(_gaze, RememberedGaze.FirstLooks - 1)).Result);
        Assert.True(_gaze.WaitUntilIdle(Long));
        Assert.False(_gaze.Trusted);
        Assert.Null(_gaze.Seen(_eyes.Look(900, 500, 3000)));

        // So few of them say little about how good it is, and it has to be better than the calibrated way, here 14 cm off.
        for (int i = 0; i < 2; i++) _gaze.LookedAt(_eyes.Take(_gaze, 1000 + 300 * i, 550, old: (600 + 300 * i, 550)), asked: true);
        Assert.True(_gaze.WaitUntilIdle(Long));
        // A look learned right after others waits for its turn, ten times as long as the learning took; then the next frame starts it.
        for (var end = DateTime.UtcNow + Long; !_gaze.Trusted && DateTime.UtcNow < end; Thread.Sleep(20))
        {
            _gaze.See(new byte[3], 1, 1, 3, Array.Empty<float[]>(), Array.Empty<float>(), 1, 3100);
            Assert.True(_gaze.WaitUntilIdle(Long));
        }
        Assert.True(_gaze.Trusted);
        Assert.NotNull(_gaze.Seen(_eyes.Look(900, 500, 3200)));
    }

    [Fact]
    public void ALookFarFromTheDot_IsNotBelieved_UnlessThreeInARowSayTheSame_ThenEverythingMoves()
    {
        _eyes.Teach(_gaze);
        const double Aside = 500;   // DIPs, 17 cm: about 16 degrees
        int known = Known();

        for (int i = 0; i < 5; i++) _gaze.LookedAt(_eyes.Take(_gaze, 400 + 200 * i, 500, said: (400 + 200 * i + Aside, 500), came: (1900, 100)), asked: false);
        Assert.Equal(known, Known());                       // a bubble that popped while the eyes were elsewhere

        for (int i = 0; i < 2; i++) _gaze.LookedAt(_eyes.Take(_gaze, 400 + 300 * i, 400, said: (400 + 300 * i + Aside, 400)), asked: true);
        Assert.Equal(known, Known());
        _gaze.LookedAt(_eyes.Take(_gaze, 900, 700, said: (900 + Aside, 700)), asked: true);
        Assert.Equal(known + 3, Known());                   // three times the same: the camera or the screen has moved
        double off = Off(_gaze, _eyes, aside: Aside / MadeUpEyes.Width * MadeUpEyes.WidthCm);
        Assert.True(off < 4, $"{off:F2} cm off");           // everywhere, not only at those three places

        _gaze.LookedAt(_eyes.Take(_gaze, 1200, 300, said: (1200 + Aside, 300)), asked: true);
        Assert.Equal(known + 4, Known());                   // close by: it counts at once
    }

    /// <summary>Quick Recal's five bubbles, looked at by these eyes; the places are said to have been <paramref name="aside"/> DIPs further right.</summary>
    /// <param name="missed">The bubble during which they looked at the far corner instead.</param>
    private List<RememberedGaze.Taken> Five(double aside = 0, int missed = -1, MadeUpEyes? eyes = null) => CalibrationBubbles.Few(MadeUpEyes.Width - 700, MadeUpEyes.Height).Select((p, i) =>
        (eyes ?? _eyes).Take(_gaze, i == missed ? (p.X > 600 ? 40 : 1900) : p.X, p.Y, said: (p.X + aside, p.Y))).ToList();

    /// <summary>Quick Recal: the person stops and looks at five bubbles because the gaze dot is off. That is always believed.
    /// A small miss is only five more looks; a big one means the webcam or the screen was pushed, so all of it moves.</summary>
    [Theory]
    [InlineData(.5, 0, -1, 5)]
    [InlineData(9, 9, -1, 5)]
    [InlineData(9, 9, 1, 4)]   // one the eyes never came to: the others count
    public void PutRightByHand_ItIsAlwaysBelieved_AndEverythingMoves_WhenItWasWellOff(double aside, double moved, int missed, int learned)
    {
        _eyes.Teach(_gaze);
        int known = Known();
        Assert.True(_gaze.PutRight(Five(aside / MadeUpEyes.WidthCm * MadeUpEyes.Width, missed)).Result);
        Assert.Equal(known + learned, Known());
        double off = Off(_gaze, _eyes, aside: moved);
        Assert.True(off < 3, $"{off:F2} cm off");
    }

    /// <summary>One or two looks, or somebody else's eyes, are no reason to move everything that is known. Whoever asked
    /// hears that nothing was learned.</summary>
    [Theory]
    [InlineData("two of them seen")]
    [InlineData("two missed")]
    [InlineData("somebody else")]
    public void PutRightByHand_WithTooLittleToGoBy_ChangesNothing(string how)
    {
        _eyes.Teach(_gaze);
        int known = Known();
        double before = Off(_gaze, _eyes);
        var five = Five(MadeUpEyes.Width * .13, how == "two missed" ? 1 : -1, how == "somebody else" ? new MadeUpEyes(2) : null);
        if (how == "two missed") five[2] = Five(MadeUpEyes.Width * .13, 2)[2];
        Assert.False(_gaze.PutRight(how == "two of them seen" ? five.Take(2).ToList() : five).Result);
        Assert.Equal(known, Known());
        Assert.True(_gaze.Trusted);
        Assert.Equal(before, Off(_gaze, _eyes), .5);
    }

    /// <summary>Quick Recal teaches the same five places every time: however often, that is no whole calibration.</summary>
    [Fact]
    public void TheSameFewPlacesAgainAndAgain_AreNotEnoughToShowIt()
    {
        _gaze.UseScreen(MadeUpEyes.Screen());
        _gaze.Collecting = true;
        for (int i = 0; i < 4; i++) _gaze.PutRight(Five());
        Assert.Equal(20, Known());
        Assert.False(_gaze.Trusted);
    }

    /// <summary>A calibration's bubbles, looked at by these eyes, except those they missed: then they were somewhere else.</summary>
    private List<RememberedGaze.Taken> Bubbles(MadeUpEyes eyes, params int[] missed) => CalibrationBubbles.All(MadeUpEyes.Width, MadeUpEyes.Height).Select((p, i) =>
        missed.Contains(i) ? eyes.Take(_gaze, (p.X + 900) % MadeUpEyes.Width, (p.Y + 500) % MadeUpEyes.Height, said: p) : eyes.Take(_gaze, p.X, p.Y)).ToList();

    /// <summary>What a calibration is worth is known before anything changes: its looks fit what is remembered, or at
    /// least each other. A person who looked elsewhere half of the time is asked, and the memory stays as it was.</summary>
    [Fact]
    public async System.Threading.Tasks.Task ABadCalibration_IsToldFromAGoodOne_AndFromSomebodyElses()
    {
        _gaze.UseScreen(MadeUpEyes.Screen());
        _gaze.Collecting = true;
        int[] half = { 0, 2, 4, 6, 9, 11 };
        Assert.False((await _gaze.Judge(Bubbles(_eyes, half))).Good);                           // nothing is remembered yet
        Assert.Null((await _gaze.Judge(Bubbles(_eyes).Take(RememberedGaze.FirstLooks - 1).ToList())).Good);
        var first = await _gaze.Judge(Bubbles(_eyes));
        Assert.True(first.Good);
        Assert.Equal(0, _gaze.Looks);
        await _gaze.Calibrated(first);
        Assert.Equal(13, Known());
        Assert.True(_gaze.Trusted);

        var other = new MadeUpEyes(2);
        Assert.True((await _gaze.Judge(Bubbles(_eyes))).Good);
        Assert.False((await _gaze.Judge(Bubbles(other, half))).Good);
        Assert.Null((await _gaze.Judge(Bubbles(other).Take(6).ToList())).Good);
        var few = await _gaze.Judge(Bubbles(_eyes).Take(6).ToList());
        Assert.True(few.Good == null && few.Known);         // too few for a calibration, enough to see that nobody else sits here
        await _gaze.Calibrated(few);
        Assert.Equal(19, Known());
        Assert.True(_gaze.Trusted);
        var others = await _gaze.Judge(Bubbles(other));
        Assert.True(others.Good);
        await _gaze.Calibrated(others);
        Assert.Equal(13, Known());
        double off = Off(_gaze, other);
        Assert.True(off < 3, $"{off:F2} cm off");
    }

    /// <summary>A calibration that fits neither what is remembered nor itself, and the person keeps it all the same.
    /// Nobody can say who sits there, so nothing is forgotten, but the calibrated way is what they get: it is all that
    /// knows these eyes. Then they look at bubbles, and whichever dot is nearer to those wins.</summary>
    [Theory]
    [InlineData("the same person")]
    [InlineData("somebody else")]
    [InlineData("nobody known before")]
    public async System.Threading.Tasks.Task ABadCalibrationThatIsKept_ShowsTheCalibratedWay_UntilTheBubblesSayOtherwise(string who)
    {
        _gaze.UseScreen(MadeUpEyes.Screen());
        _gaze.Collecting = true;
        bool known = who != "nobody known before", same = who != "somebody else";
        if (known) await _gaze.Calibrated(await _gaze.Judge(Bubbles(_eyes)));
        Assert.Equal(known, _gaze.Trusted);
        var here = same ? _eyes : new MadeUpEyes(2);
        var bad = await _gaze.Judge(Bubbles(here, known ? new[] { 0, 1, 2, 4, 5, 6, 8, 9, 11 } : new[] { 0, 2, 4, 6, 9, 11 }));
        Assert.False(bad.Good);
        await _gaze.Calibrated(bad);
        Assert.Equal(known ? 13 : bad.There.Count, Known());
        Assert.False(_gaze.Trusted);
        Assert.Null(_gaze.Seen(here.Look(900, 500, 4000)));
        Assert.True(_gaze.Last is { At: 4000 });            // it does look on

        var next = new RememberedGaze();                    // also after CCP was closed
        next.UseScreen(MadeUpEyes.Screen());
        Assert.True(next.WaitUntilIdle(Long));
        Assert.False(next.Trusted);

        if (!known) return;                                 // so much was wrong that this memory is no use before the next calibration

        // The calibrated way is 4 cm off on every bubble when it is good, 9 when it is not.
        double old = (same ? 9 : 4) / MadeUpEyes.WidthCm * MadeUpEyes.Width;
        int bubbles = 0;
        for (var r = new Random(6); bubbles < 12 && !_gaze.Trusted; bubbles++)
        {
            double x = 300 + 1300 * r.NextDouble(), y = 100 + 900 * r.NextDouble();
            _gaze.LookedAt(here.Take(_gaze, x, y, old: (x + old, y)), asked: true);
            Assert.True(_gaze.WaitUntilIdle(Long));
        }
        if (same) Assert.InRange(bubbles, 2, 3);            // one could be chance
        else Assert.False(_gaze.Trusted);
    }

    /// <summary>On a laptop all places lie close together. There a dot that says nothing is not further off than a fair one
    /// on a big screen, and still somebody else, a glance elsewhere and eyes nobody could see are found out.</summary>
    [Theory]
    [InlineData(.42)]   // 13 inches
    [InlineData(.49)]
    [InlineData(.76)]   // 24 inches
    public async System.Threading.Tasks.Task OnASmallScreenToo_ABadCalibrationAndOtherEyes_AreFoundOut(double size)
    {
        MadeUpEyes eyes = new(1, size), other = new(2, size);
        _gaze.UseScreen(MadeUpEyes.Screen(size: size));
        _gaze.Collecting = true;
        var r = new Random(3);
        List<RememberedGaze.Taken> Anywhere() => CalibrationBubbles.All(MadeUpEyes.Width, MadeUpEyes.Height)
            .Select(p => eyes.Take(_gaze, r.NextDouble() * MadeUpEyes.Width, r.NextDouble() * MadeUpEyes.Height, said: p)).ToList();

        for (int i = 0; i < 4; i++) Assert.False((await _gaze.Judge(Anywhere())).Good);
        var missed = Bubbles(eyes, 4);
        var verdict = await _gaze.Judge(missed);
        Assert.True(verdict.Good);
        Assert.Equal(missed.Where((_, i) => i != 4), verdict.There);
        await _gaze.Calibrated(await _gaze.Judge(Bubbles(eyes)));
        Assert.True(_gaze.Trusted);

        for (int i = 0; i < 4; i++) { verdict = await _gaze.Judge(Anywhere()); Assert.False(verdict.Known || verdict.Good == true); }
        missed = Bubbles(eyes, 7);
        verdict = await _gaze.Judge(missed);
        Assert.True(verdict.Known && verdict.Good == true);
        Assert.Equal(missed.Where((_, i) => i != 7), verdict.There);
        Assert.False(await _gaze.PutRight(Five(eyes: other)));
        Assert.True(await _gaze.PutRight(Five(eyes: eyes)));
        verdict = await _gaze.Judge(Bubbles(other));
        Assert.True(verdict.Good == true && !verdict.Known);
    }

    /// <summary>The webcam showed the calibrated way enough, and this one nothing. That says nothing against what is remembered.</summary>
    [Fact]
    public async System.Threading.Tasks.Task ACalibrationWithoutASingleLook_LeavesTheDotAsItWas()
    {
        _gaze.UseScreen(MadeUpEyes.Screen());
        _gaze.Collecting = true;
        await _gaze.Calibrated(await _gaze.Judge(Bubbles(_eyes)));
        await _gaze.Calibrated(await _gaze.Judge(new List<RememberedGaze.Taken>()));
        Assert.True(_gaze.Trusted);
        Assert.Equal(13, Known());
    }

    /// <summary>Hair over an eye, or its glasses in the light: there are looks for a few bubbles only, while the calibrated way
    /// has enough of all. Those few tell whether these are the eyes that are remembered; by how much everything is off they do not.</summary>
    [Theory]
    [InlineData(1, true)]
    [InlineData(3, true)]
    [InlineData(1, false)]
    [InlineData(3, false)]
    public async System.Threading.Tasks.Task ACalibrationWithAFewLooks_TellsWhetherTheseAreTheKnownEyes(int looks, bool known)
    {
        _gaze.UseScreen(MadeUpEyes.Screen());
        _gaze.Collecting = true;
        await _gaze.Calibrated(await _gaze.Judge(Bubbles(_eyes)));
        var before = _gaze.Seen(_eyes.Look(900, 500, 3000));
        var who = known ? _eyes : new MadeUpEyes(2);
        var few = await _gaze.Judge(new[] { (300.0, 300.0), (1500.0, 800.0), (900.0, 200.0) }.Take(looks).Select(p => who.Take(_gaze, p.Item1, p.Item2)).ToList());
        Assert.Equal((known, null), (few.Known, few.Good));
        await _gaze.Calibrated(few);
        Assert.Equal(known, _gaze.Trusted);
        Assert.Equal(known ? 13 + looks : 13, Known());
        if (known) Assert.InRange(Math.Abs(_gaze.Seen(_eyes.Look(900, 500, 4000))!.Value.X - before!.Value.X), 0, 40);
    }

    /// <summary>The eyes stayed on the bubble before: two looks that are alike, for two places. Which of them is wrong cannot
    /// be seen from the looks, whatever the place was; the irises say it.</summary>
    [Fact]
    public async System.Threading.Tasks.Task ABubbleTheEyesNeverCameTo_IsTheOneLeftOut()
    {
        MadeUpEyes eyes = new();
        _gaze.UseScreen(MadeUpEyes.Screen());
        _gaze.Collecting = true;
        var places = CalibrationBubbles.Shuffled(CalibrationBubbles.All(MadeUpEyes.Width, MadeUpEyes.Height), MadeUpEyes.Width, MadeUpEyes.Height, new Random(1));
        for (int missed = 1; missed < places.Length; missed += 2)
        {
            var looks = places.Select((p, i) => i == missed ? eyes.Take(_gaze, places[i - 1].X, places[i - 1].Y, said: p) : eyes.Take(_gaze, p.X, p.Y)).ToList();
            looks[missed].Stayed = true;
            Assert.Equal(looks.Where((_, i) => i != missed), (await _gaze.Judge(looks)).There);
        }
    }

    /// <summary>These eyes follow the bubble of Quick Recal. What comes back is what was taken of it.</summary>
    /// <param name="trail">Seconds by which they are behind it.</param>
    private IReadOnlyList<RememberedGaze.Taken> Follow(MadeUpEyes eyes, double trail, double aside = 0, Func<double, bool>? seen = null, int perSecond = 30)
    {
        double from = _follows += 100, way = CalibrationBubbles.WayMs / 1000.0;
        (double X, double Y) At(double s) => CalibrationBubbles.Along((s - from) / way, MadeUpEyes.Width, MadeUpEyes.Height);
        for (double s = 0; s <= way; s += 1.0 / perSecond)
            if (seen?.Invoke(s / way) != false && At(from + s - trail) is var (x, y)) _gaze.Seen(eyes.Look(x + aside, y, from + s));
        return _gaze.Followed(from + .3, from + way, At);
    }
    private double _follows = 5000;

    [Theory]
    [InlineData(0, 30)]
    [InlineData(.15, 30)]
    [InlineData(.3, 30)]
    [InlineData(.15, 10)]   // a slow webcam
    public void AFollowedBubble_PutsTheDotRight_HoweverFarTheEyesTrailIt(double trail, int perSecond)
    {
        _eyes.Teach(_gaze);
        const double aside = 200;                                  // DIPs: the webcam was pushed
        var looks = Follow(_eyes, trail, aside, perSecond: perSecond);
        Assert.InRange(looks.Count, 10, 16);
        Assert.True(_gaze.PutRight(looks).Result);
        Assert.True(_gaze.WaitUntilIdle(TimeSpan.FromSeconds(30)));
        foreach (var (x, y) in new[] { (500.0, 300.0), (1000.0, 800.0), (1500.0, 500.0) })
        {
            (double X, double Y)? dot = null;
            for (int i = 0; i < 8; i++) dot = _gaze.Seen(_eyes.Look(x + aside, y, _follows + 50 + x + i / 30.0));
            Assert.InRange(Math.Abs(dot!.Value.X - x), 0, 70);
            Assert.InRange(Math.Abs(dot.Value.Y - y), 0, 70);
        }
    }

    [Theory]
    [InlineData("on less than half of it", false)]
    [InlineData("not in the middle of it", true)]
    [InlineData("never", false)]
    public void AFollowedBubble_CountsWhenTheEyesWereSeenOnHalfOfItsWay(string seen, bool counts)
    {
        _eyes.Teach(_gaze);
        Assert.Equal(counts, Follow(_eyes, .15, seen: s => seen switch { "never" => false, "not in the middle of it" => s is < .4 or > .6, _ => s < .4 }).Count > 0);
    }

    [Fact]
    public void AFollowedBubble_ThatOtherEyesFollowed_OrNobodyDid_ChangesNothing()
    {
        _eyes.Teach(_gaze);
        Assert.False(_gaze.PutRight(Follow(new MadeUpEyes(2), .15)).Result);
        double from = _follows += 100;
        for (int i = 0; i < 195; i++) _gaze.Seen(_eyes.Look(900, 500, from + i / 30.0));   // they stared at one place
        Assert.False(_gaze.PutRight(_gaze.Followed(from + .3, from + 6.5, s => CalibrationBubbles.Along((s - from) / 6.5, MadeUpEyes.Width, MadeUpEyes.Height))).Result);
    }

    /// <summary>A webcam in the dark: the irises hardly tell two bubbles apart, and seem to have stayed. The looks fit all the same.</summary>
    [Fact]
    public async System.Threading.Tasks.Task ABubbleTheEyesDidComeTo_IsNotLeftOut_BecauseTheIrisesSaySo()
    {
        _gaze.UseScreen(MadeUpEyes.Screen());
        _gaze.Collecting = true;
        var looks = Bubbles(_eyes);
        for (int i = 0; i < looks.Count; i += 2) looks[i].Stayed = true;
        Assert.Equal(looks, (await _gaze.Judge(looks)).There);
    }

    /// <summary>Restless eyes, or a poor webcam: every look is 4.5 degrees off in some direction. On a small screen as well
    /// as on a big one that is no reason to take them for somebody else's and forget everything.</summary>
    [Theory]
    [InlineData(.42)]
    [InlineData(1)]
    public async System.Threading.Tasks.Task RestlessEyes_AreStillThoseOfTheSamePerson(double size)
    {
        MadeUpEyes eyes = new(1, size);
        _gaze.UseScreen(MadeUpEyes.Screen(size: size));
        _gaze.Collecting = true;
        await _gaze.Calibrated(await _gaze.Judge(Bubbles(eyes)));
        double cm = 60 * Math.Tan(4.5 * Math.PI / 180) / size;     // of the big screen, in whose points the places are given
        var r = new Random(8);
        var restless = CalibrationBubbles.All(MadeUpEyes.Width, MadeUpEyes.Height).Select(p =>
        {
            double way = 2 * Math.PI * r.NextDouble();
            return eyes.Take(_gaze, p.X + Math.Cos(way) * cm / MadeUpEyes.WidthCm * MadeUpEyes.Width, p.Y + Math.Sin(way) * cm / MadeUpEyes.HeightCm * MadeUpEyes.Height, said: p);
        }).ToList();
        Assert.True((await _gaze.Judge(restless)).Known);
    }

    /// <summary>A bubble the eyes never came to is found out, by somebody new and by somebody known, wherever it was. No good
    /// one goes with it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async System.Threading.Tasks.Task ABubbleTheEyesMissed_TeachesNothing(bool known)
    {
        _gaze.UseScreen(MadeUpEyes.Screen());
        _gaze.Collecting = true;
        if (known) _eyes.Teach(_gaze);
        for (int missed = 0; missed < 13; missed += 3)
        {
            var looks = Bubbles(_eyes, missed);
            var verdict = await _gaze.Judge(looks);
            Assert.True(verdict.Good);
            Assert.Equal(looks.Where((_, i) => i != missed), verdict.There);
        }
        Assert.Equal(13, (await _gaze.Judge(Bubbles(_eyes))).There.Count);
    }

    /// <summary>Everything remembered is 9 cm off (the webcam was pushed since). The next calibration puts it right, and
    /// what was learned before still helps.</summary>
    [Fact]
    public void ACalibration_RepairsAMemoryThatIsOffEverywhere_AndKeepsIt()
    {
        const double Aside = 260;   // DIPs, 9 cm
        _gaze.UseScreen(MadeUpEyes.Screen());
        _gaze.Collecting = true;
        _gaze.Calibrated(_gaze.Judge(Enumerable.Range(0, 16).Select(i => (X: 60 + 520 * (i * 7 % 16 % 4), Y: 60 + 320 * (i * 7 % 16 / 4)))
            .Select(p => _eyes.Take(_gaze, p.X, p.Y, said: (p.X + Aside, p.Y))).ToList()).Result);
        Assert.Equal(16, Known());
        double before = Off(_gaze, _eyes);
        Assert.True(before > 6, $"{before:F2} cm off");
        _gaze.Calibrated(_gaze.Judge(_eyes.Dots(_gaze)).Result);
        Assert.Equal(32, Known());
        double after = Off(_gaze, _eyes);
        Assert.True(after < 2.6, $"{after:F2} cm off");
    }

    /// <summary>Somebody watches a video in the middle while bubbles float by and pop: learning those places would pull
    /// the dot after the bubbles, a little further each time.</summary>
    [Fact]
    public void ABubbleThatFloatedByRestingEyes_TeachesNothing_OneTheyJumpedToDoes()
    {
        _eyes.Teach(_gaze);
        int known = Known();
        for (int i = 0; i < 6; i++) _gaze.LookedAt(_eyes.Take(_gaze, 1000, 550, said: (1000, 650), came: (1010, 540)), asked: false);
        _gaze.LookedAt(_eyes.Take(_gaze, 1000, 550), asked: false);     // and nobody knows where these came from
        Assert.Equal(known, Known());
        _gaze.LookedAt(_eyes.Take(_gaze, 1000, 550, came: (400, 300)), asked: false);
        Assert.Equal(known + 1, Known());

        // While the calibrated way is the dot, it pops them, and that is often far from where the eyes are.
        foreach (var at in Astray) _gaze.LookedAt(_eyes.Take(_gaze, 1000, 550, said: at, old: at), asked: true);
        known = Known();
        Assert.False(_gaze.Trusted);
        _gaze.LookedAt(_eyes.Take(_gaze, 1000, 550, came: (400, 300)), asked: false);
        Assert.Equal(known, Known());
    }

    /// <summary>Everything learned so far, also what waits for its turn: that is what the file gets.</summary>
    private int Known()
    {
        _gaze.Flush();
        Assert.True(_gaze.WaitUntilIdle(Long));
        return GazeMemoryFile.Load(MadeUpEyes.Screen().Key).Looks.Count;
    }

    [Fact]
    public void WorseThanTheCalibratedWay_ItStepsBack_AndReturnsWhenItIsBetter()
    {
        _eyes.Teach(_gaze);
        var strange = new MadeUpEyes(2);
        for (int i = 0; i < 3; i++) _gaze.LookedAt(strange.Take(_gaze, 500 + 300 * i, 500, old: (500 + 300 * i, 500)), asked: true);
        Assert.True(_gaze.WaitUntilIdle(Long));
        Assert.False(_gaze.Trusted);
        Assert.Null(_gaze.Seen(_eyes.Look(900, 500, 3000)));

        // The next time CCP starts it still knows that, instead of showing the worse dot again.
        int known = Known();
        var next = new RememberedGaze();
        next.UseScreen(MadeUpEyes.Screen());
        Assert.True(next.WaitUntilIdle(Long));
        Assert.False(next.Trusted);
        Assert.Equal(known, next.Looks);

        for (int i = 0; i < 8; i++) next.LookedAt(_eyes.Take(next, 300 + 180 * i, 600, old: (300 + 180 * i + 400, 600)), asked: true);
        Assert.True(next.WaitUntilIdle(Long));
        Assert.True(next.Trusted);
    }

    /// <summary>Somebody turns to another screen in the bubble test: both ways are far off then, and which of them was
    /// less so is chance. It says nothing about them.</summary>
    [Fact]
    public void ABubbleNobodyLookedAt_IsNoReasonToStepBack()
    {
        _eyes.Teach(_gaze);
        for (int i = 0; i < 4; i++) _gaze.LookedAt(_eyes.Take(_gaze, 300 + 40 * i, 300, said: (1700 - 300 * i, 900), old: (380 + 40 * i, 340)), asked: true);
        Assert.True(_gaze.WaitUntilIdle(Long));
        Assert.True(_gaze.Trusted);
    }

    /// <summary>A glance at another monitor. The dot that remembers follows it far off this screen, while the calibrated
    /// one stays at the edge, so by accident it is not far from the bubble. The good looks before that count for more.</summary>
    [Fact]
    public void AGlanceAtAnotherMonitor_DoesNotOutweighTheGoodLooks()
    {
        _eyes.Teach(_gaze);
        for (int i = 0; i < 3; i++) _gaze.LookedAt(_eyes.Take(_gaze, 500 + 300 * i, 500, old: (650 + 300 * i, 500)), asked: true);   // the calibrated way 5 cm off
        _gaze.LookedAt(_eyes.Take(_gaze, 1900, 300, said: (500, 300), old: (730, 300)), asked: true);                              // 8 cm, this one 49
        Assert.True(_gaze.WaitUntilIdle(Long));
        Assert.True(_gaze.Trusted);
    }

    /// <summary>The dot has gone wrong, in no direction that could be put right. It steps back for the calibrated way,
    /// also when that is 10 cm off, as it often is on a big screen.</summary>
    [Fact]
    public void WrongInEveryDirection_ItStepsBack_AlsoForAPoorCalibratedWay()
    {
        _eyes.Teach(_gaze);
        foreach (var (x, y) in Astray) _gaze.LookedAt(_eyes.Take(_gaze, 1000, 550, said: (x, y), old: (x - 285, y)), asked: true);
        Assert.True(_gaze.WaitUntilIdle(Long));
        Assert.False(_gaze.Trusted);
    }

    /// <summary>Three places 15 to 17 cm from (1000, 550), each to another side: too far to be learned, too unlike to move anything.</summary>
    private static readonly (double X, double Y)[] Astray = { (1490, 550), (510, 550), (1000, 980) };

    /// <summary>In the bubble test the calibrated way was better and took over. Once a Quick Recal has moved everything
    /// remembered, that test says nothing any more, or the repaired dot would stay hidden.</summary>
    [Fact]
    public void PutRightByHand_ADotThatHadSteppedBack_Returns()
    {
        _eyes.Teach(_gaze);
        const double Pushed = 230;   // DIPs, 8 cm
        foreach (var at in Astray) _gaze.LookedAt(_eyes.Take(_gaze, 1000, 550, said: at, old: at), asked: true);
        Assert.True(_gaze.WaitUntilIdle(Long));
        Assert.False(_gaze.Trusted);
        _gaze.PutRight(Five(Pushed));
        Assert.True(_gaze.WaitUntilIdle(Long));
        Assert.True(_gaze.Trusted);
        double off = Off(_gaze, _eyes, aside: Pushed / MadeUpEyes.Width * MadeUpEyes.WidthCm);
        Assert.True(off < 4, $"{off:F2} cm off");
    }

    /// <summary>The camera goes off in the very moment the consent is taken back, and asks for a last save.</summary>
    [Fact]
    public void ASaveAskedForWhileForgetting_FindsNothingToSave()
    {
        _eyes.Teach(_gaze);
        _gaze.PutRight(Five());
        Assert.True(_gaze.WaitUntilIdle(Long));
        using var busy = new ManualResetEventSlim(); using var goOn = new ManualResetEventSlim();
        // Another write holds the folder, so the forgetting has begun but cannot delete yet.
        var other = new Thread(() => GazeMemoryFile.Save("another monitor", Array.Empty<GazeLook>(), null, () => { busy.Set(); goOn.Wait(Long); return false; }));
        other.Start();
        Assert.True(busy.Wait(Long));
        var forgetting = new Thread(_gaze.Forget);
        forgetting.Start();
        Assert.True(SpinWait.SpinUntil(() => _gaze.Screen == null, Long));
        _gaze.Flush();
        Thread.Sleep(100);
        goOn.Set();
        Assert.True(forgetting.Join(Long) && other.Join(Long));
        Assert.True(_gaze.WaitUntilIdle(Long));
        Assert.Empty(Files());
    }

    /// <summary>The consent goes while the worker is in the middle of a save, or of loading what it will show: taking it
    /// back does not wait, and nothing comes back afterwards.</summary>
    [Fact]
    public void ForgettingInTheMiddleOfItsWork_DoesNotWait_AndNothingComesBack()
    {
        var old = (GazeMemoryFile.Lock, GazeMemoryFile.Unlock);
        using var inside = new ManualResetEventSlim(); using var goOn = new ManualResetEventSlim();
        byte[] Hold(byte[] b) { inside.Set(); Assert.True(goOn.Wait(Long)); return b; }
        try
        {
            _eyes.Teach(_gaze);
            _gaze.PutRight(Five());
            Assert.True(_gaze.WaitUntilIdle(Long));
            GazeMemoryFile.Lock = Hold;
            _gaze.Flush();
            Assert.True(inside.Wait(Long));
            _gaze.Forget();                                 // returns although the worker is stuck
            Assert.False(_gaze.Trusted);
            Assert.Empty(Files());
            goOn.Set();
            Assert.True(_gaze.WaitUntilIdle(Long));
            Assert.Empty(Files());

            GazeMemoryFile.Lock = null;
            _eyes.Teach(_gaze);                             // and a new start works
            Assert.True(_gaze.Trusted);
            Assert.Equal(16, _gaze.Looks);
            Assert.Equal(16, Known());

            inside.Reset(); goOn.Reset();
            GazeMemoryFile.Unlock = Hold;
            var next = new RememberedGaze();
            next.UseScreen(MadeUpEyes.Screen());
            Assert.True(inside.Wait(Long));
            next.Forget();
            goOn.Set();
            Assert.True(next.WaitUntilIdle(Long));
            Assert.False(next.Trusted);
            Assert.Equal(0, next.Looks);
            Assert.Empty(Files());
        }
        finally { goOn.Set(); (GazeMemoryFile.Lock, GazeMemoryFile.Unlock) = old; }
    }

    [Fact]
    public void SomebodyElsesCalibration_ReplacesTheOldEyes_TheSamePersonsIsAdded()
    {
        _eyes.Teach(_gaze);
        _gaze.Calibrated(_gaze.Judge(_eyes.Dots(_gaze)).Result);
        Assert.Equal(32, Known());
        var other = new MadeUpEyes(2);
        _gaze.Calibrated(_gaze.Judge(other.Dots(_gaze)).Result);
        Assert.Equal(16, Known());
    }

    [Fact]
    public void ACalibration_CountsAtOnce_AlsoRightAfterAnotherLearning()
    {
        for (int i = 0; i < 3; i++)
        {
            _eyes.Teach(_gaze);
            Assert.True(_gaze.Trusted);
            Assert.Equal(16, _gaze.Looks);
            _gaze.Forget();
            Assert.False(_gaze.Trusted);
        }
    }

    [Fact]
    public void ItRemembersTheNextTime_OnThisScreenOnly_UntilItHasToForget()
    {
        _eyes.Teach(_gaze);
        _gaze.Flush();
        Assert.True(_gaze.WaitUntilIdle(Long));
        Assert.Single(Files());

        var next = new RememberedGaze();
        next.UseScreen(MadeUpEyes.Screen());
        Assert.True(next.WaitUntilIdle(Long));
        Assert.True(next.Trusted);
        Assert.InRange(Off(next, _eyes), 0, 2.6);

        next.UseScreen(MadeUpEyes.Screen("another monitor"));
        Assert.True(next.WaitUntilIdle(Long));
        Assert.False(next.Trusted);
        Assert.Equal(0, next.Looks);

        next.UseScreen(MadeUpEyes.Screen());
        next.Forget();
        Assert.Empty(Files());
        Assert.False(next.Trusted);
        Assert.Equal(0, next.Looks);
        Assert.Null(next.Take(0, 1e9, _ => (1, 1)));
        next.Flush();
        Assert.True(next.WaitUntilIdle(Long));
        Assert.Empty(Files());                              // nothing comes back with the next save
    }

    [Fact]
    public void TheFile_GoesThroughTheHeadsLock_AndAnUnreadableOneIsLearnedAgain()
    {
        var old = (GazeMemoryFile.Lock, GazeMemoryFile.Unlock);
        static byte[] Flip(byte[] b) => b.Select(v => (byte)(v ^ 0x5A)).ToArray();
        try
        {
            (GazeMemoryFile.Lock, GazeMemoryFile.Unlock) = (Flip, Flip);
            _eyes.Teach(_gaze);
            _gaze.Flush();
            Assert.True(_gaze.WaitUntilIdle(Long));
            var file = Assert.Single(Files());
            Assert.NotEqual(1, BitConverter.ToInt32(File.ReadAllBytes(file)));   // not the plain file's first number
            Assert.True(GazeMemoryFile.Save(MadeUpEyes.Screen().Key, GazeMemoryFile.Load(MadeUpEyes.Screen().Key).Looks, new[] { (1.5, 8.25) }));
            var (looks, misses) = GazeMemoryFile.Load(MadeUpEyes.Screen().Key);
            Assert.Equal((1.5, 8.25), Assert.Single(misses));
            Assert.Equal(16, looks.Count);
            Assert.All(looks, l => Assert.Equal(GazeLook.Frames, l.Seen.Length));

            (GazeMemoryFile.Lock, GazeMemoryFile.Unlock) = (null, null);
            Assert.Empty(GazeMemoryFile.Load(MadeUpEyes.Screen().Key).Looks);
            File.WriteAllBytes(file, new byte[] { 1, 2, 3 });
            Assert.Empty(GazeMemoryFile.Load(MadeUpEyes.Screen().Key).Looks);
            if (!OperatingSystem.IsWindows())
            {
                Assert.True(GazeMemoryFile.Save("plain", looks));
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(GazeMemoryFile.PathOf("plain")));
            }
        }
        finally { (GazeMemoryFile.Lock, GazeMemoryFile.Unlock) = old; }
    }

    [Fact]
    public void APlaceBesideTheScreen_OrTooFewFrames_IsNoLook()
    {
        _gaze.UseScreen(MadeUpEyes.Screen());
        for (int i = 0; i < 8; i++) _gaze.Seen(_eyes.Look(100, 100, 10 + i / 30.0));
        Assert.NotNull(_gaze.Take(10, 11, _ => (0, MadeUpEyes.Height)));
        Assert.Null(_gaze.Take(10, 11, _ => (-1, 500)));
        Assert.Null(_gaze.Take(10, 11, _ => (500, MadeUpEyes.Height + 1)));
        Assert.Null(_gaze.Take(10, 11, _ => (double.NaN, 1)));
        Assert.Null(_gaze.Take(10.12, 11, _ => (100, 100)));
    }

    [Fact]
    public void TooManyLooks_TheOldestInTheCrowdGoes()
    {
        _gaze.UseScreen(MadeUpEyes.Screen());
        GazeLook At(double x, double y, int day)
        {
            var look = _eyes.Take(_gaze, x, y).Look;
            return new GazeLook { Seen = look.Seen, When = new DateTime(2026, 1, 1).AddDays(day) };
        }
        var looks = Enumerable.Range(0, 12).Select(i => At(1000 + i, 500, i + 1)).Append(At(50, 1000, 0)).ToList();
        RememberedGaze.Thin(looks, 8);
        Assert.Equal(8, looks.Count);
        Assert.Contains(looks, l => l.When.Day == 1);        // alone in its corner, so it stays although it is the oldest
        Assert.Contains(looks, l => l.When.Day == 13);       // the newest of the crowd
    }

    [Fact]
    public void TheDot_StandsStillInALook_AndIsThereAtOnceAfterAJump()
    {
        var steady = new GazeSteady(); var r = new Random(3);
        double Shake() => (r.NextDouble() + r.NextDouble() + r.NextDouble() - 1.5) * 2;   // about a cm
        double t = 0, moved = 0; (double X, double Y) dot = default;
        for (int i = 0; i < 60; i++, t += .033)
        {
            var next = steady.Add(20 + Shake(), 15 + Shake(), t);
            if (i > 20) moved = Math.Max(moved, Math.Sqrt(Math.Pow(next.X - dot.X, 2) + Math.Pow(next.Y - dot.Y, 2)));
            dot = next;
        }
        Assert.InRange(moved, 0, .35);
        Assert.InRange(Math.Abs(dot.X - 20) + Math.Abs(dot.Y - 15), 0, 1);
        for (int i = 0; i < 3; i++, t += .033) dot = steady.Add(50 + Shake(), 30 + Shake(), t);
        Assert.InRange(Math.Abs(dot.X - 50) + Math.Abs(dot.Y - 30), 0, 3);
    }
}
