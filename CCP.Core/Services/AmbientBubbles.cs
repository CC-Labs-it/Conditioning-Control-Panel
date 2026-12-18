using System;
using System.Collections.Generic;
using ConditioningControlPanel.Models;

namespace ConditioningControlPanel.Services
{
    /// <summary>
    /// The ambient-pop daily XP bucket (WPF BubbleService, feat/xp-economy, #1019/#1026): 5 XP a
    /// pop, lucky rolls from the same bucket, capped at 300 per local calendar day with LAZY
    /// rollover on the {day key, paid} pair in AppSettings. No Save() here - a per-pop disk write
    /// would be the expensive half of a 5 XP grant; the counter rides out with the next save.
    /// </summary>
    public static class AmbientBubbleXp
    {
        public const int DailyXpCap = 300;

        /// <summary>Paid today, 0..cap. Read-only: a stale day key reads as 0 without mutating settings. Row B235: the
        /// key is Gregorian, and a key an older build wrote today in the member's own calendar still counts.</summary>
        public static int PaidToday(AppSettings? s)
        {
            if (s == null || !LocalDayKey.IsSameDay(s.AmbientBubbleXpDayKey, DateTime.Now)) return 0;
            return Math.Clamp(s.AmbientBubbleXpPaidToday, 0, DailyXpCap);
        }

        public static int RemainingToday(AppSettings? s) => Math.Max(0, DailyXpCap - PaidToday(s));

        /// <summary>Draw <paramref name="earnedXp"/> from the bucket; returns what it can actually pay
        /// (a lucky roll near the ceiling pays the remainder, not nothing).</summary>
        public static int Take(AppSettings? s, int earnedXp)
        {
            if (s == null) return earnedXp;
            var now = DateTime.Now;
            var today = LocalDayKey.For(now);
            if (!LocalDayKey.IsSameDay(s.AmbientBubbleXpDayKey, now))
            {
                s.AmbientBubbleXpDayKey = today;
                s.AmbientBubbleXpPaidToday = 0;
            }
            else if (!string.Equals(s.AmbientBubbleXpDayKey, today, StringComparison.Ordinal))
                s.AmbientBubbleXpDayKey = today;   // row B235: an old-form key of today is rewritten, its count kept
            var paidSoFar = Math.Max(0, s.AmbientBubbleXpPaidToday);   // hand-edited negatives read as 0
            var remaining = DailyXpCap - paidSoFar;
            if (remaining <= 0) return 0;
            var pay = Math.Min(earnedXp, remaining);
            s.AmbientBubbleXpPaidToday = paidSoFar + pay;
            return pay;
        }
    }

    /// <summary>
    /// One ambient bubble (WPF BubbleService.cs:3314-3377,4081-4091): the motion, wobble,
    /// breathe and pop-burst math of <c>Bubble.AnimateFrame</c>, one logical step (~30 ms) per
    /// <see cref="Step"/>. Positions are WPF's: DIPs of the bubble's own screen (screen px / scaling),
    /// top-left of the <see cref="Size"/> box. The head only draws and hit-tests.
    /// </summary>
    public sealed partial class AmbientBubble
    {
        public int Screen;
        public double X, Y, Size, Angle, Scale = 1, Fade = 1;
        public bool Clickable, Popping, Lucky;
        public bool AmbientTrigger;
        /// <summary>WPF TREAT_FADE_TELEGRAPH_MS: the last stretch of a treat's life, over which it breathes faster.</summary>
        public const double TreatFadeTelegraphMs = 1500;
        private double _treatDanger;
        /// <summary>The treat clock left (WPF _treatLifeRemainingMs); 0 for a bubble without one.</summary>
        public double TreatLifeRemainingMs => _treatLifeMs;
        private bool _treatArmed;

        /// <summary>WPF _isTreat (BubbleService.cs:3414-3417): a chaos treat AND an ambient trigger bubble run the same treat
        /// clock (TreatLifeMs, else 5 s); the field tells the two expiries apart by AmbientTrigger. Armed once, at the
        /// chaos spawn or at the first step of a bubble built by hand.</summary>
        private void ArmTreat()
        {
            if (_treatArmed) return;
            _treatArmed = true;
            if (Spec is { IsLive: false, IsDarter: false, IsFreeze: false, IsHeart: false, IsDroplet: false,
                    IsEscort: false, IsTease: false, IsBrittle: false } spec)
                _treatLifeMs = spec.TreatLifeMs > 0 ? spec.TreatLifeMs : 5000;
        }
        private readonly DateTime _eggBornUtc = DateTime.UtcNow;
        private bool _eggRolled;
        public bool ClaimedByAvatar { get; private set; }

        // WPF BubbleService.cs:705-739, 2967-2989. Call only when the head gates allow an egg.
        public bool TryClaimForAvatar(Random random, DateTime nowUtc = default)
        {
            if (ClaimedByAvatar || Popping || !AmbientTrigger || Spec is not { Payload: not null, IsLive: false, IsDarter: false, IsFreeze: false } ||
                Spec.VariantId is "video" or "htlink" || _eggRolled || (nowUtc == default ? DateTime.UtcNow : nowUtc).Subtract(_eggBornUtc).TotalMilliseconds <= 4000) return false;
            _eggRolled = true;
            if (random.Next(100) >= 10) return false;
            ClaimedByAvatar = true;
            return true;
        }

        public void ReleaseAvatarClaim() => ClaimedByAvatar = false;
        /// <summary>A Chaos run's bubble (WPF Bubble with a spec); null for a plain ambient one.</summary>
        public Chaos.EffectBubbleSpec? Spec;
        private double _startX, _top, _bottom, _speed, _wobbleOffset, _timeAlive, _treatLifeMs;
        private double _teaseCenterX, _teaseCenterY, _teaseLifeMs;
        private bool _dissolving;
        /// <summary>WPF Dissolve: a chaos treat nobody popped fades out (no pop burst).</summary>
        public bool Dissolving => _dissolving;
        /// <summary>WPF BubbleLayer.BubbleItem skin fields: a drawn skin id (null = soap), its seed and start,
        /// whether the pop burst was handed over and whether that burst now draws the dying body.</summary>
        public string? Skin;
        /// <summary>WPF Bubble._skin: the worn skin id (soap when none) every ambient bubble keeps for its pop sound, drawn or not.</summary>
        public string? PopSkin;
        /// <summary>WPF SpriteForNewBubble: the bubble draws the plain bubble picture instead of the mod's lock picture.</summary>
        public bool PlainSprite;
        public int SkinSeed;
        public long SkinStartMs;
        public bool SkinBurst, SkinBodyHanded;
        /// <summary>WPF BubbleItem.SkinPalette: the Disco ball's hues, taken from the mod when the bubble was made; null for other skins.</summary>
        public BubbleCore.DiscoPalette? SkinPalette;
        private int _animType;

        /// <summary>The concrete Bubbles v2 motion this bubble flies (never Mix).</summary>
        public BubbleMotionStyle Motion { get; private set; } = BubbleMotionStyle.FloatUp;
        /// <summary>WPF _spiralFade: opacity multiplier over the last stretch of a Spiral In path.</summary>
        public double MotionFade { get; private set; } = 1.0;
        private double _spiralCx, _spiralCy, _spiralR0, _spiralRadial, _spiralTurns, _spiralDir;
        private BubbleSpiralPath.State _spiral;
        // WPF BubbleService.cs:4430-4472. Coordinates are local to the unscaled bubble.
        public struct Sparkle
        {
            public double X, Y, VelX, VelY, Alpha, Size;
        }
        public Sparkle[] Sparkles { get; private set; } = Array.Empty<Sparkle>();
        /// <summary>WPF Bubble.SetLucky's gold glow radius, chosen by the head at the pop; 0 = none.</summary>
        public double LuckyGlowBlur;

        internal void StartSparkles(Random random, bool boost)
        {
            if (!Lucky && !boost) return;
            Sparkles = new Sparkle[Lucky ? 16 : 8];
            for (var i = 0; i < Sparkles.Length; i++)
            {
                var angle = random.NextDouble() * Math.PI * 2;
                var speed = 2 + random.NextDouble() * 4;
                Sparkles[i] = new Sparkle
                {
                    X = Size / 2, Y = Size / 2,
                    VelX = Math.Cos(angle) * speed, VelY = Math.Sin(angle) * speed,
                    Alpha = 1, Size = Lucky ? 4 + random.NextDouble() * 4 : 3 + random.NextDouble() * 3
                };
            }
        }

        // ---- live chaos bubble (WPF Bubble _fuseRemainingMs / _isChanneling / TickChannel) ----
        /// <summary>WPF's fuse tick: 32 ms per logical step (BubbleService.cs:4149).</summary>
        public const double FuseStepMs = 32;
        public double FuseTotalMs, FuseRemainingMs;
        /// <summary>A hold-to-defuse channel is running: the bubble is pinned and the fuse paused.</summary>
        public bool Channeling { get; private set; }
        /// <summary>Set by the defuse that completed a channel (vs a sweep's snap).</summary>
        public bool DefusedViaChannel { get; private set; }
        /// <summary>Why a live bubble went off by hand: "click", "release" or "nofocus"; null for a fuse-out or escape.</summary>
        public string? BrokenReason { get; private set; }
        /// <summary>The bubble deflates (a snap) instead of bursting.</summary>
        public bool Deflating { get; private set; }
        private double _channelMs, _channelStartFuseSec;
        private double _brittleArmMs = Chaos.ChaosTuning.BRITTLE_ARM_MS;
        /// <summary>The Brittle's arm grace left (WPF _brittleArmRemainingMs); 0 or less once a hover can shatter it.</summary>
        public double BrittleArmRemainingMs => _brittleArmMs;
        private DateTime _channelStartUtc;
        // WPF Bubble motion rows (:3334-3361, :4095-4122); FloatUp needs only _top.
        // Ambient trigger bubbles fly their spec's chaos motion row; plain ambient bubbles use Motion (Bubbles v2).
        public Chaos.ChaosMotion TriggerMotion { get; private set; }
        private double _vx, _vy, _startY, _left, _right;
        private double _darterTelegraphMs, _darterLifeMs, _darterActiveMs, _darterPhase, _darterPunch, _spankCooldown;
        public bool Spanked { get; private set; }
        public double SpankGrowth { get; private set; } = 1;
        public bool QuickCatch => !DarterTelegraphing && _darterActiveMs <= (Spec?.QuickWindowMs ?? 0);
        public double TelegraphFraction => DarterTelegraphing ? Math.Clamp(_darterTelegraphMs / Math.Max(1, Spec?.TelegraphMs ?? 1), 0, 1) : 0;
        public void Spank(Random random, double growth, double? flingDx = null, double flingDy = 0)
        {
            if (Popping || Spec?.IsDarter != true || (flingDx == null && _spankCooldown > 0)) return;
            _spankCooldown = 250;
            bool flung = flingDx.HasValue;
            double speed = Math.Sqrt(_vx * _vx + _vy * _vy);
            if (speed < 0.01) speed = Spec.DarterSpeed;
            speed = flung ? Spec.DarterSpeed * Chaos.ChaosTuning.RIPPLE_FLING_SPEED_MULT : Math.Min(speed * 1.18, Spec.DarterSpeed * 2.2);
            double angle = flingDx is double dx && dx * dx + flingDy * flingDy >= 1
                ? Math.Atan2(flingDy, dx) : random.NextDouble() * Math.PI * 2;
            _vx = Math.Cos(angle) * speed;
            _vy = Math.Sin(angle) * speed;
            _darterEscaping = false;
            _darterBounces = 0;
            _darterPunch = flung ? 0.45 : 0.35;
            if (!Spanked)
            {
                Spanked = true;
                SpankGrowth = flung ? 1 : Math.Max(1, growth);
            }
        }
        public bool DarterTelegraphing => _darterTelegraphMs > 0;
        /// <summary>WPF BubbleService.cs:3877-3893 (The Pull): turn toward a point, at most 0.065 rad per frame.</summary>
        public void SteerToward(double x, double y, double timeScale)
        {
            if (Spec?.IsDarter != true || Popping || DarterTelegraphing || _darterEscaping) return;
            double dx = x - CenterX, dy = y - CenterY;
            if (dx * dx + dy * dy <= 1) return;
            double cur = Math.Atan2(_vy, _vx), diff = Math.IEEERemainder(Math.Atan2(dy, dx) - cur, 2 * Math.PI);
            double maxTurn = 0.065 * Math.Max(TimeScaleFor(timeScale), 0.4), angle = cur + Math.Clamp(diff, -maxTurn, maxTurn), speed = Math.Sqrt(_vx * _vx + _vy * _vy);
            _vx = Math.Cos(angle) * speed; _vy = Math.Sin(angle) * speed;
        }
        private int _darterBounces;
        private bool _darterEscaping;

        public enum Result { Alive, Missed, Done, Detonated, Defused, Shattered, TeaseDenied, TreatExpired }

        /// <summary>The linked shield-bearer (WPF BubbleService.cs:2708-2709,2730).</summary>
        public AmbientBubble? Escort { get; set; }
        public AmbientBubble? OrbitTarget { get; set; }
        public int OrbitFrames { get; private set; }
        private double _orbitPhase;
        private double _roamLeft, _roamRight, _roamTop, _roamBottom, _shieldFlashMs;
        private DateTime _bounceCueUtc;
        /// <summary>The drawn opacity: the Brain Drain bubble breathes on top of its fade (BrainDrainBubble.PulseAt).</summary>
        public double DisplayFade => Fade * (Spec?.VariantId == Chaos.BrainDrainBubble.VariantId && !Popping ? Chaos.BrainDrainBubble.PulseAt(_timeAlive) : 1);
        public double ShieldOpacity => _shieldFlashMs > 0 && !Safety.GentleVisuals.On ? 0.95 : 0.45 + 0.10 * Math.Sin(_timeAlive * 4);
        /// <summary>WPF BubbleService.cs:4307,4464-4474: faint through the arm grace, steady while frozen, else a pulse on the bubble's own clock.</summary>
        public double BrittleCrackOpacity(bool frozen) => _brittleArmMs > 0 ? 0.25 : frozen ? 0.45 : 0.70 + 0.25 * Math.Sin(_timeAlive * 6);
        public bool BounceShield(DateTime now)
        {
            _shieldFlashMs = 320;
            if ((now - _bounceCueUtc).TotalMilliseconds < 200) return false;
            _bounceCueUtc = now;
            return true;
        }

        /// <summary>WPF BubbleService.cs:2716: reserve the escort orbit inside the work area.</summary>
        public void InsetChaperoneBounds(double escortSize)
        {
            double ring = Math.Max(Chaos.ChaosTuning.CHAPERONE_ORBIT_RADIUS_DIP,
                (Size + escortSize) / 2 + Chaos.ChaosTuning.CHAPERONE_ORBIT_GAP_DIP);
            double inset = ring + escortSize / 2 - Size / 2;
            _roamLeft += inset; _roamRight -= inset;
            _roamTop += inset; _roamBottom -= inset;
            if (_roamRight < _roamLeft) _roamLeft = _roamRight = (_roamLeft + _roamRight) / 2;
            if (_roamBottom < _roamTop) _roamTop = _roamBottom = (_roamTop + _roamBottom) / 2;
            X = Math.Clamp(X, _roamLeft, _roamRight);
            Y = Math.Clamp(Y, _roamTop, _roamBottom);
        }
        /// <summary>A live threat the player defuses by holding (WPF NeedsHoldDefuse for the plain lives).</summary>
        public bool IsLiveThreat => Spec is { IsLive: true, IsDarter: false, IsFreeze: false, IsTease: false };
        public double FuseSecLeft => Math.Max(0, FuseRemainingMs) / 1000.0;
        /// <summary>WPF DefuseJudgeFuseSec: a held snap is judged at the channel's start (the fuse pauses).</summary>
        public double DefuseJudgeFuseSec => DefusedViaChannel ? _channelStartFuseSec : FuseSecLeft;
        public double FuseFraction => FuseTotalMs > 0 ? Math.Clamp(FuseRemainingMs / FuseTotalMs, 0, 1) : 0;
        /// <summary>WPF _channelScale: the bubble shrinks under the hold.</summary>
        public double ChannelScale => Channeling
            ? 1.0 - (1.0 - Chaos.ChaosTuning.CHANNEL_MIN_SCALE) * Math.Clamp(_channelMs / Chaos.ChaosTuning.DEFUSE_HOLD_MS, 0, 1)
            : _heldScale;
        /// <summary>WPF keeps _channelScale where a completed hold left it (CompleteDefuse :4767, CompleteResist :2996),
        /// so the deflate starts from the shrunken bubble; 1 otherwise.</summary>
        private double _heldScale = 1.0;

        /// <summary>WPF OnPlayerPress on a live bubble: start the channel, or trigger it in the grip when
        /// the focus cannot pay ("nofocus"). Returns what the field reports.</summary>
        public Result Press(bool canChannel, DateTime nowUtc)
        {
            if (Popping || Channeling || !IsLiveThreat) return Result.Alive;
            if (!canChannel) return GoOff("nofocus");
            Channeling = true;
            _channelMs = 0;
            _channelStartUtc = nowUtc;
            _channelStartFuseSec = FuseSecLeft;
            return Result.Alive;
        }

        /// <summary>A sweep snaps it (WPF Pop() on a live bubble, e.g. DefuseAllLive): full pay, no channel.</summary>
        public bool Snap()
        {
            if (Popping || !IsLiveThreat) return false;
            Channeling = false;
            Popping = true;   // WPF BubbleService.cs:4672,3786: a swept Pop bursts; only a held defuse deflates (#3502).
            return true;
        }

        /// <summary>WPF manual pause: the hold quietly cancels (no detonation, no completion).</summary>
        public void CancelChannel() { Channeling = false; _channelMs = 0; }

        private Result GoOff(string? reason)
        {
            Channeling = false;
            BrokenReason = reason;
            Popping = true;
            return Result.Detonated;
        }

        /// <summary>WPF TickChannel: the hold must stay pressed and on the bubble for DEFUSE_HOLD_MS;
        /// letting go under CLICK_THRESHOLD_MS reads as a click, later as a release; both trigger.
        /// The hold is wall time since the press (WPF :4531), not steps.</summary>
        private Result TickChannel(bool held, double cursorX, double cursorY, DateTime nowUtc)
        {
            _channelMs = Math.Max(0, (nowUtc - _channelStartUtc).TotalMilliseconds);
            if (!held || !Contains(cursorX, cursorY))
                return GoOff(!held && _channelMs < Chaos.ChaosTuning.CLICK_THRESHOLD_MS ? "click" : "release");
            if (_channelMs < Chaos.ChaosTuning.DEFUSE_HOLD_MS) return Result.Alive;
            Channeling = false;
            DefusedViaChannel = true;
            _heldScale = Chaos.ChaosTuning.CHANNEL_MIN_SCALE;   // WPF TickChannel :4755-4756 at t = 1
            Popping = Deflating = true;
            return Result.Defused;
        }

        /// <summary>WPF Bubble ctor for a plain ambient bubble. <paramref name="area"/> is the screen's
        /// working area in px, <paramref name="scaling"/> its DPI scale.</summary>
        public static AmbientBubble Spawn(Random r, int screen, double areaX, double areaY, double areaW, double areaH,
            double scaling, AppSettings s, double? modScale, bool clickable, MotionLevel level,
            BubbleMotionStyle motion = BubbleMotionStyle.FloatUp)
        {
            var b = new AmbientBubble { Screen = screen, Clickable = clickable };
            b.Size = BubbleSizing.Scale(r.Next(BubbleSizing.BaseMinDip, BubbleSizing.BaseMaxDip), s.BubblesSize, modScale);
            b._speed = 1.0 + r.NextDouble();   // 1.0 to 2.0 DIP/step
            var boost = s.BubbleSpeedBoost;      // dashboard speed slider, up to +500%
            if (boost > 0) b._speed *= 1.0 + Math.Clamp(boost, 0, 500) / 100.0;
            // Bubbles v2: the owned styles honour MotionLevel.Reduced at half speed (FloatUp untouched).
            if (motion == BubbleMotionStyle.Mix) motion = BubbleMotionStyle.FloatUp;
            b.Motion = motion;
            if (motion != BubbleMotionStyle.FloatUp) b._speed *= BubbleMotionRoll.SpeedMult(level);
            b._animType = r.Next(4);
            b._wobbleOffset = r.NextDouble() * 100;
            b.Angle = r.Next(360);
            b._top = areaY / scaling - b.Size - 50;
            b.X = b._startX = (areaX + r.Next(50, (int)Math.Max(100, areaW - b.Size - 50))) / scaling;
            b._left = areaX / scaling;   // WPF _screenLeft/_screenRight: Froth never pushes it off its screen
            b._right = (areaX + areaW) / scaling - b.Size;
            b._bottom = (areaY + areaH) / scaling + 50;
            b.Y = motion == BubbleMotionStyle.Rain
                ? areaY / scaling - b.Size          // Rain: start just above the top
                : (areaY + areaH) / scaling;        // start at the bottom
            if (motion == BubbleMotionStyle.SpiralIn)
            {
                // WPF: spawn on a ring around the screen centre at a random angle, either direction.
                b._spiralCx = (areaX + areaW / 2.0) / scaling;
                b._spiralCy = (areaY + areaH / 2.0) / scaling;
                b._spiralR0 = BubbleSpiralPath.StartRadius(Math.Min(areaW, areaH) / scaling);
                b._spiralRadial = b._speed * BubbleSpiralPath.RadialPerSpeed;
                b._spiralTurns = BubbleSpiralPath.Turns(level);
                b._spiralDir = r.Next(2) == 0 ? 1 : -1;
                b._spiral = BubbleSpiralPath.Start(b._spiralR0, r.NextDouble() * Math.PI * 2);
                b.PlaceOnSpiral();
            }
            return b;
        }

        /// <summary>WPF Bubble ctor with a Chaos spec on its motion row (chaos runs pass FloatUp; a Chaperone roams): the spec's size, the chaos
        /// pace (bigger drifts slower, SpeedMult, CHAOS_SPEED_MULT), the ambient wobble and rise.</summary>
        public static AmbientBubble SpawnChaos(Random r, int screen, double areaX, double areaY, double areaW, double areaH,
            double scaling, Chaos.EffectBubbleSpec spec, Chaos.ChaosMotion motion = Chaos.ChaosMotion.FloatUp, int ambientSpeedBoost = 0)
        {
            // WPF Bubble ctor (BubbleService.cs:3433-3434): a spec'd bubble is Math.Max(60, (int)Math.Round(spec.SizePx)) DIPs.
            var b = new AmbientBubble { Screen = screen, Clickable = true, Spec = spec, Size = SpecSize(spec.SizePx) };
            b.ArmTreat();
            if (spec.IsLive) b.FuseTotalMs = b.FuseRemainingMs = Math.Max(1, spec.FuseMs);   // WPF :3362
            b._speed = (1.0 + r.NextDouble()) * Math.Clamp(1.4 - (b.Size - 150) / 220.0, 0.6, 1.4)
                       * Math.Max(0.1, spec.SpeedMult) * Chaos.ChaosTuning.CHAOS_SPEED_MULT;
            // WPF BubbleService.cs:3308: ambient boost precedes motion velocity calculation.
            b._speed *= 1.0 + Math.Clamp(ambientSpeedBoost, 0, 500) / 100.0;
            b._animType = r.Next(4);
            b._wobbleOffset = r.NextDouble() * 100;
            b.Angle = r.Next(360);
            b._top = areaY / scaling - b.Size - 50;
            b.X = b._startX = (areaX + r.Next(50, (int)Math.Max(100, areaW - b.Size - 50))) / scaling;
            b.Y = (areaY + areaH) / scaling;
            b.TriggerMotion = motion;
            b._left = areaX / scaling;
            b._right = (areaX + areaW) / scaling - b.Size;
            b._bottom = (areaY + areaH) / scaling + 50;
            switch (motion)
            {
                case Chaos.ChaosMotion.RainDown: b.Y = areaY / scaling - b.Size; break;
                case Chaos.ChaosMotion.RoamBounce:
                    b.Y = (areaY + r.Next(50, (int)Math.Max(100, areaH - b.Size - 50))) / scaling;
                    var ang = r.NextDouble() * Math.PI * 2;
                    b._vx = Math.Cos(ang) * b._speed * 1.4;
                    b._vy = Math.Sin(ang) * b._speed * 1.4;
                    break;
                case Chaos.ChaosMotion.SideDrift:
                    b.Y = b._startY = (areaY + r.Next(120, (int)Math.Max(240, areaH - b.Size - 120))) / scaling;
                    var fromLeft = r.Next(2) == 0;
                    b.X = b._startX = fromLeft ? b._left - b.Size : b._right + b.Size;
                    b._vx = (fromLeft ? 1 : -1) * b._speed * 1.15;
                    break;
            }
            if (spec.SpawnAtPxX is double px && spec.SpawnAtPxY is double py)
            {
                b.X = b._startX = px / scaling - b.Size / 2;
                b.Y = py / scaling - b.Size / 2;
            }
            if (spec.IsDarter)
            {
                b.Spanked = spec.IsSweeper;
                b._darterTelegraphMs = Math.Max(0, spec.TelegraphMs);
                b._darterLifeMs = Math.Max(1, spec.LifetimeMs);
                if (motion != Chaos.ChaosMotion.RoamBounce)
                {
                    double a = r.NextDouble() * Math.PI * 2;
                    b._vx = Math.Cos(a); b._vy = Math.Sin(a);
                }
                double magnitude = Math.Sqrt(b._vx * b._vx + b._vy * b._vy);
                if (magnitude < 0.001) { b._vx = 1; b._vy = 0; magnitude = 1; }
                b._vx = b._vx / magnitude * spec.DarterSpeed;
                b._vy = b._vy / magnitude * spec.DarterSpeed;
            }
            if (spec.IsTease)
            {
                b.Y = (areaY + r.Next(50, (int)Math.Max(100, areaH - b.Size - 50))) / scaling;
                b._teaseCenterX = (areaX / scaling + (areaX + areaW) / scaling - b.Size) / 2;
                b._teaseCenterY = (areaY / scaling - b.Size - 50 + (areaY + areaH) / scaling + 50) / 2;
                b._teaseLifeMs = Chaos.ChaosTuning.TEASE_LIFE_MS;
            }
            if (spec.IsChaperoneLive)
            {
                b._roamLeft = areaX / scaling;
                b._roamRight = (areaX + areaW) / scaling - b.Size;
                b._roamTop = areaY / scaling;
                b._roamBottom = (areaY + areaH) / scaling - b.Size;
                b.Y = b._roamTop + r.NextDouble() * Math.Max(0, b._roamBottom - b._roamTop);
                double a = r.NextDouble() * 2 * Math.PI;
                b._vx = Math.Cos(a) * b._speed * 1.4;
                b._vy = Math.Sin(a) * b._speed * 1.4;
            }
            return b;
        }

        /// <summary>WPF _size for a spec'd bubble: whole DIPs, never under 60 (a gold droplet's 58 draws at 60).</summary>
        public static double SpecSize(double sizePx) => Math.Max(60, (int)Math.Round(sizePx));

        /// <summary>WPF BubbleService.cs:2743: a surviving Bound half becomes faster and more urgent.</summary>
        public void Enrage()
        {
            if (Popping || Spec is not { IsLive: true }) return;
            FuseRemainingMs = Math.Max(600, FuseRemainingMs / 2);
            _speed *= Chaos.ChaosTuning.BOUND_ENRAGE_SPEED_MULT;
            _vx *= Chaos.ChaosTuning.BOUND_ENRAGE_SPEED_MULT;   // WPF BubbleService.cs:2751-2752: roaming halves move by velocity
            _vy *= Chaos.ChaosTuning.BOUND_ENRAGE_SPEED_MULT;
            Enraged = true;
        }

        /// <summary>WPF Bubble.Enrage red flare (BubbleService.cs:2756): the renderer draws it.</summary>
        public bool Enraged { get; private set; }

        /// <summary>WPF MirrorVelocityFrom (BubbleService.cs:2738): the second Bound half pulls against the first.</summary>
        public void MirrorVelocityFrom(AmbientBubble other) { _vx = -other._vx; _vy = -other._vy; }

        internal (double X, double Y) Velocity => (_vx, _vy);

        /// <summary>The Echo's skip roll (WPF _random in AnimateFrame). Tests may seed it.</summary>
        public static Random EchoSkip { get; set; } = new();

        /// <summary>WPF DANGER_TELEGRAPH_MS: the last stretch of a live fuse breathes faster and deeper.</summary>
        public const double DangerTelegraphMs = 1200;

        /// <summary>WPF _dangerFactor (BubbleService.cs:4360-4363, 4407-4409): 0 until the last DangerTelegraphMs of a
        /// live fuse (or the last TreatFadeTelegraphMs of a treat), then ramps to 1 at fuse-out. Visual only.</summary>
        public double DangerFactor
        {
            get
            {
                if (_treatLifeMs > 0 || _treatDanger > 0) return _treatDanger;
                if (Spec is not { IsLive: true } || FuseTotalMs <= 0) return 0;
                double dangerMs = Math.Min(FuseTotalMs, DangerTelegraphMs);
                return FuseRemainingMs < dangerMs ? Math.Clamp(1.0 - FuseRemainingMs / Math.Max(1, dangerMs), 0, 1) : 0;
            }
        }

        /// <summary>Draw scale this step: the pop scale plus WPF's breathe (:4231): 0.06 x sin(7.5 t),
        /// faster and deeper as the danger ramps; video/htlink breathe 60% calmer (:3233).</summary>
        public double DrawScale
        {
            get
            {
                if (Spec?.IsDarter == true) return Scale;
                if (Spec?.IsTease == true) return Scale + 0.10 * Math.Sin(_timeAlive * 5.2);
                double calm = Spec?.VariantId is "video" or "htlink" ? 0.4 : 1.0, d = DangerFactor;
                return Scale + (0.06 + d * 0.0225 * calm) * Math.Sin(_timeAlive * (7.5 + d * 9.0 * calm) + _wobbleOffset);
            }
        }

        /// <summary>WPF's three fuse-ring phases (BubbleService.cs:4166-4190) as ARGB, the ring's
        /// opacity in the alpha: yellow while burning, a yellow/red flash from RING_FLASH_FROM_MS,
        /// solid red with a quickening pulse in the brink window.</summary>
        public uint FuseRingArgb
        {
            get
            {
                double brinkMs = Math.Min(FuseTotalMs * 0.30, Chaos.ChaosTuning.RING_BRINK_MS);
                double flashMs = Math.Min(FuseTotalMs * 0.65, Chaos.ChaosTuning.RING_FLASH_FROM_MS);
                if (FuseRemainingMs <= brinkMs)
                {
                    double pulse = 0.5 + 0.5 * Math.Sin(_timeAlive * (18.0 + DangerFactor * 34.0));
                    return Argb(0.65 + 0.35 * pulse, 255, 45, 45);
                }
                if (FuseRemainingMs <= flashMs)
                {
                    double f = 0.5 + 0.5 * Math.Sin(_timeAlive * 14.0);
                    return Argb(0.8 + 0.2 * f, 255, (byte)(45 + (210 - 45) * f), (byte)(45 + (40 - 45) * f));
                }
                return Argb(1.0, 255, 210, 40);
            }
        }

        private static uint Argb(double opacity, byte r, byte g, byte b) =>
            ((uint)Math.Round(Math.Clamp(opacity, 0, 1) * 255) << 24) | ((uint)r << 16) | ((uint)g << 8) | b;

        public double FreezeOffsetX, FreezeOffsetY;
        public double CenterX => X + Size / 2 + FreezeOffsetX;
        public double CenterY => Y + Size / 2 + FreezeOffsetY;

        /// <summary>WPF BubbleService.cs:3277-3286 hit disc for a chaos bubble: plain bubbles grow with
        /// the run's hitbox scale (and x1.4 for a live one under the magnet), clamped 1-2; precision
        /// pickups keep their natural disc.</summary>
        public static double ChaosHitSize(Chaos.EffectBubbleSpec spec, double size, double hitboxScale, bool liveMagnet)
        {
            if (!IsPlainEffect(spec)) return size;
            double mult = Math.Clamp(hitboxScale, 1, 2);
            if (liveMagnet && spec.IsLive) mult = Math.Clamp(mult * 1.4, 1, 2);
            return Math.Max(size, Math.Round(size * mult));
        }

        /// <summary>WPF plainEffectBubble (BubbleService.cs:3446-3449): pickups, prism, escorts, the Tease and the Brittle are
        /// not plain, so they keep their natural hitbox and stay fully visible under the Blindfold.</summary>
        public static bool IsPlainEffect(Chaos.EffectBubbleSpec spec) =>
            !spec.IsDarter && !spec.IsFreeze && !spec.IsGolden && !spec.IsHeart
            && !spec.IsDroplet && !spec.IsPrism && !spec.IsEscort && !spec.IsTease && !spec.IsBrittle;

        /// <summary>WPF _baseOpacity (BubbleService.cs:3456): the Blindfold's spawn-time opacity for a plain effect bubble.</summary>
        public double BaseOpacity { get; private set; } = 1.0;

        /// <summary>WPF opacityMult at spawn: a plain effect bubble takes it, clamped 0.2-1; everything else stays at 1.</summary>
        public void ApplyBlindfold(double opacityMult) =>
            BaseOpacity = Spec != null && IsPlainEffect(Spec) ? Math.Clamp(opacityMult, 0.2, 1.0) : 1.0;

        /// <summary>WPF BubbleService.cs:5306-5307: a rabbit born under the Spanker carries no catch hint (a click smacks it).</summary>
        public bool HintSuppressed { get; set; }

        /// <summary>WPF BubbleService.cs:4299-4331. The Pull (positive) leans a chaos bubble toward the cursor outside a 30 DIP
        /// dead zone; Cam Girl's flee (negative) pushes it away inside 260 DIP, fading with distance and kept on its screen.
        /// The cursor is in the bubble's own DIPs; slow-mo scales the step.</summary>
        public void ApplyCursorPull(double pull, double cursorX, double cursorY, double timeScale)
        {
            if (pull == 0 || Spec == null || Popping) return;
            double ts = TimeScaleFor(timeScale), cx = X + Size / 2.0, cy = Y + Size / 2.0;
            if (pull > 0)
            {
                double dx = cursorX - cx, dy = cursorY - cy, d = Math.Sqrt(dx * dx + dy * dy);
                if (d <= 30) return;
                double step = pull * ts;
                X += dx / d * step;
                Y += dy / d * step;
                _startX += dx / d * step;   // Float and Rain re-base X from _startX: keep the drift
                return;
            }
            const double FleeRadius = 260;
            double fdx = cx - cursorX, fdy = cy - cursorY, fd = Math.Sqrt(fdx * fdx + fdy * fdy);
            if (fd >= FleeRadius || fd <= 1) return;
            double flee = -pull * ts * (1.0 - fd / FleeRadius);
            X = Math.Clamp(X + fdx / fd * flee, _left, Math.Max(_left, _right));
            Y = Math.Clamp(Y + fdy / fd * flee, _top + Size, Math.Max(_top + Size, _bottom - Size));
            _startX = Math.Clamp(_startX + fdx / fd * flee, _left, Math.Max(_left, _right));
        }

        private double _hitSize;
        /// <summary>WPF _hitSize: sampled at spawn, independent of later sprite animation. Unset = the sprite size.</summary>
        public double HitSize => _hitSize > 0 ? _hitSize : Size;

        /// <summary>WPF HintYOffDip (BubbleService.cs:3260, :3467-3469, :5315): the verb-hint pill's centre sits this far below
        /// the bubble's centre, inside the window's pop-headroom pad, clamped so it never clips a small bubble's window.</summary>
        public static double HintYOffset(double size, double hitSize, bool darter)
        {
            const int WindowPad = 34;   // WPF BubbleService.cs:2689
            int s = (int)size, hit = (int)hitSize;
            int popPad = (int)Math.Ceiling(s * (1.9 - 1.0) / 2.0);
            int winPad = darter ? Math.Max(WindowPad, (int)Math.Round(s * 1.3)) : Math.Max(WindowPad + (hit - s + 1) / 2, popPad);
            return s / 2.0 + Math.Clamp(winPad - 24.0, 2.0, 14.0);
        }

        /// <summary>WPF hint pill opacity: a linear 0.55 to 1 over 800 ms, reversed, forever (a 1.6 s triangle).</summary>
        public static double HintPulse(long ms)
        {
            double phase = (ms % 1600 + 1600) % 1600 / 800.0;
            return 0.55 + 0.45 * (phase <= 1 ? phase : 2 - phase);
        }

        /// <summary>WPF ChaosModeService.cs:371,378: the spawn samples the current boon and upgrade.</summary>
        public void ApplyChaosHitbox(double hitboxScale, bool liveMagnet)
        {
            if (Spec == null) return;
            var hit = ChaosHitSize(Spec, Size, hitboxScale, liveMagnet);
            _hitSize = hit > Size ? hit : 0;
        }

        /// <summary>WPF ContainsPx: inside the hit disc (the sprite's own size for a plain bubble).</summary>
        public bool Contains(double x, double y)
        {
            double dx = x - CenterX, dy = y - CenterY, r = HitSize / 2 * _frothShown;   // WPF :3177: a merged bubble is hit at its grown size
            return dx * dx + dy * dy <= r * r;
        }

        /// <summary>WPF Bubble.TimeScale (BubbleService.cs:2639-2640): the chaos slow-mo for a run's own bubble
        /// (an ambient one, plain or trigger, has no slow-mo and reads 1), times the global
        /// <see cref="Chaos.ChaosTuning.FIELD_PACE"/> on EVERY bubble. Every motion step and every
        /// countdown that WPF scales by ts reads this, so the factor is applied once, here.</summary>
        public double TimeScaleFor(double chaosTimeScale) =>
            (Spec == null || AmbientTrigger ? 1.0 : Math.Max(0, chaosTimeScale)) * Chaos.ChaosTuning.FIELD_PACE;

        /// <summary>One logical step. <paramref name="held"/> and the cursor (global DIPs) feed a
        /// running defuse channel; a channel pins the bubble and pauses the fuse (WPF :3796).
        /// <paramref name="timeScale"/> below 1 is the chaos slow-mo; see <see cref="TimeScaleFor"/>.</summary>
        public Result Step(bool held = false, double cursorX = 0, double cursorY = 0, DateTime nowUtc = default, double timeScale = 1.0)
        {
            if (ClaimedByAvatar) return Result.Alive;
            double ts = TimeScaleFor(timeScale);
            if (Popping)
            {
                // WPF BubbleService.cs:3931-3958, in WPF's order: a held defuse or a resisted red bubble
                // deflates (a limp shrink with a wobble, no burst), an expired treat dissolves in place,
                // a darter bursts bigger and slower, anything else pops (lucky pops linger ~50% longer).
                if (Deflating)
                {
                    _timeAlive += 0.02;
                    Scale = Math.Max(0.05, Scale - 0.085);
                    Fade -= 0.075;
                    Angle += Math.Sin(_timeAlive * 40) * 6;   // limp wobble
                }
                else if (_dissolving)
                {
                    Scale = Math.Max(0.1, Scale - 0.02);
                    Fade -= 0.05;
                }
                else if (Spec?.IsDarter == true)
                {
                    Scale += 0.07;
                    Fade -= 0.030;
                }
                else
                {
                    Scale += 0.04;
                    Fade -= Lucky ? 0.044 : 0.066;
                    Angle += 2;
                }
                // WPF BubbleService.cs:3960-3984: particles move before gravity and fade.
                for (var i = 0; i < Sparkles.Length; i++)
                {
                    ref var sp = ref Sparkles[i];
                    sp.X += sp.VelX;
                    sp.Y += sp.VelY;
                    sp.VelY += 0.15;
                    sp.Alpha -= Lucky ? 0.04 : 0.06;
                }
                return Fade <= 0 ? Result.Done : Result.Alive;
            }
            // WPF BubbleService.cs:3992: a press held on the red bubble pins it like a defuse channel
            // (no motion, no treat life, no breathe clock) so it cannot drift out from under the cursor.
            if (Resisting) return Result.Alive;
            if (Spec is { IsEscort: true })
            {
                _timeAlive += 0.02;   // WPF BubbleService.cs:3957: breathe while orbiting
                var target = OrbitTarget;
                if (target == null || target.Popping)
                {
                    Popping = _dissolving = true;   // WPF BubbleService.cs:4135-4139: the orphaned escort dissolves quietly
                    return Result.Alive;
                }
                _orbitPhase += 2 * Math.PI * 0.032 / Chaos.ChaosTuning.CHAPERONE_ORBIT_PERIOD_SEC * Math.Max(ts, 0.15);
                double radius = Math.Max(Chaos.ChaosTuning.CHAPERONE_ORBIT_RADIUS_DIP,
                    (target.Size + Size) / 2 + Chaos.ChaosTuning.CHAPERONE_ORBIT_GAP_DIP);
                X = target.CenterX + Math.Cos(_orbitPhase) * radius - Size / 2;
                Y = target.CenterY + Math.Sin(_orbitPhase) * radius - Size / 2;
                OrbitFrames++;
                return Result.Alive;
            }
            if (_shieldFlashMs > 0) _shieldFlashMs = Math.Max(0, _shieldFlashMs - FuseStepMs);
            if (Spec?.IsBrittle == true)
            {
                // WPF BubbleService.cs:4156-4170: the natural disc is touch-only.
                if (_brittleArmMs > 0) _brittleArmMs -= FuseStepMs;
                else if (Contains(cursorX, cursorY)) { Popping = true; return Result.Shattered; }
            }
            if (Channeling) return TickChannel(held, cursorX, cursorY, nowUtc);
            // WPF :4147-4193: the fuse burns 32 ms a step; fuse-out detonates.
            if (Spec is { IsLive: true } && FuseRemainingMs > 0)
            {
                FuseRemainingMs -= FuseStepMs * ts;   // WPF :4227: slow-mo makes live fuses last longer
                if (FuseRemainingMs <= 0) return GoOff(null);
            }
            // WPF BubbleService.cs:4404-4411 / Dissolve :5042: a treat (a chaos treat or an ambient trigger bubble)
            // only gets so long on screen. Its clock burns at the field's pace, it breathes faster over the last
            // TreatFadeTelegraphMs (the live fuse's danger ramp), then it dissolves away unpopped.
            ArmTreat();
            if (_treatLifeMs > 0)
            {
                _treatLifeMs -= FuseStepMs * ts;
                _treatDanger = _treatLifeMs < TreatFadeTelegraphMs ? Math.Clamp(1.0 - _treatLifeMs / TreatFadeTelegraphMs, 0, 1) : 0;
                if (_treatLifeMs <= 0)
                {
                    Popping = _dissolving = true;
                    return Result.TreatExpired;
                }
            }
            _timeAlive += 0.02;
            if (Spec?.IsTease == true)
            {
                double dx = _teaseCenterX - X, dy = _teaseCenterY - Y, d = Math.Sqrt(dx * dx + dy * dy);
                if (d > 8) { X += dx / d * Chaos.ChaosTuning.TEASE_CENTER_PULL_DIP * ts; Y += dy / d * Chaos.ChaosTuning.TEASE_CENTER_PULL_DIP * ts; }
                X += Math.Sin(_timeAlive * 9) * 1.6;
                Y += Math.Cos(_timeAlive * 7) * 1.2;
                _teaseLifeMs -= FuseStepMs * ts;
                if (_teaseLifeMs <= 0) { Popping = _dissolving = true; return Result.TeaseDenied; }   // WPF Denied :5015-5019: the quiet dissolve
                return Result.Alive;
            }
            if (Spec is { IsDarter: true })
            {
                // WPF BubbleService.cs:3842-3918, 3956-3960.
                _darterPhase += 0.5 * Math.Max(ts, 0.4);
                _darterPunch = Math.Max(0, _darterPunch - 0.05);
                Scale = SpankGrowth + 0.10 * Math.Sin(_darterPhase) + _darterPunch;
                _spankCooldown = Math.Max(0, _spankCooldown - FuseStepMs);
                if (_darterTelegraphMs > 0) _darterTelegraphMs -= FuseStepMs;
                else
                {
                    _darterActiveMs += FuseStepMs * Math.Max(ts, 0.15);
                    X += _vx * ts; Y += _vy * ts;
                    double top = _top + Size + 50, bottom = _bottom - Size - 50;
                    if (!_darterEscaping)
                    {
                        bool hit = false;
                        if (X < _left) { X = _left; _vx = Math.Abs(_vx); hit = true; }
                        else if (X > _right) { X = _right; _vx = -Math.Abs(_vx); hit = true; }
                        if (Y < top) { Y = top; _vy = Math.Abs(_vy); hit = true; }
                        else if (Y > bottom) { Y = bottom; _vy = -Math.Abs(_vy); hit = true; }
                        if (hit)
                        {
                            _darterPunch = 0.22;
                            _darterEscaping = ++_darterBounces >= Chaos.ChaosBubbleVariants.DARTER_MAX_BOUNCES;
                        }
                    }
                    else
                    {
                        double pad = Size + 80;
                        if (X < _left - pad || X > _right + pad || Y < top - pad || Y > bottom + pad)
                            return Result.Done;
                    }
                }
                _darterLifeMs -= FuseStepMs * Math.Max(ts, 0.15);
                return _darterLifeMs <= 0 ? Result.Done : Result.Alive;
            }
            double offset = 0;
            switch (_animType)
            {
                case 0: offset = Math.Sin(_timeAlive * 6) * 25; Angle = (Angle + 0.34) % 360; break;
                case 1: offset = Math.Sin(_timeAlive * 7.5) * 30; Angle = (Angle + 0.14) % 360; break;
                case 2: offset = Math.Cos(_timeAlive * 5.4) * 25; Angle = (Angle - 0.66) % 360; break;
                case 3: offset = Math.Sin(_timeAlive * 3) * 30 + Math.Cos(_timeAlive * 6) * 15; Angle = (Angle + 0.54) % 360; break;
            }
            // WPF BubbleService.cs:4193-4198: a doubled thing never floats clean, its drift stutters and skips.
            if (Spec?.IsEcho == true)
            {
                offset += Math.Sin(_timeAlive * 27) * 3.5;
                if (EchoSkip.NextDouble() < 0.05) _timeAlive += 0.05;
            }
            if (Spec is { IsChaperoneLive: true })
            {
                X += _vx * ts; Y += _vy * ts;
                if (X < _roamLeft) { X = _roamLeft; _vx = Math.Abs(_vx); }
                else if (X > _roamRight) { X = _roamRight; _vx = -Math.Abs(_vx); }
                if (Y < _roamTop) { Y = _roamTop; _vy = Math.Abs(_vy); }
                else if (Y > _roamBottom) { Y = _roamBottom; _vy = -Math.Abs(_vy); }
                return Result.Alive;
            }
            bool exited;
            switch (TriggerMotion)
            {
                case Chaos.ChaosMotion.RainDown:
                    Y += _speed * ts * _frothDrift; X = _startX + offset; exited = Y > _bottom; break;
                case Chaos.ChaosMotion.RoamBounce:
                    X += _vx * ts * _frothDrift; Y += _vy * ts * _frothDrift;   // WPF BubbleService.cs:4270-4271
                    if (X < _left) { X = _left; _vx = Math.Abs(_vx); }
                    else if (X > _right) { X = _right; _vx = -Math.Abs(_vx); }
                    double topB = _top + Size + 50, botB = _bottom - Size - 50;
                    if (Y < topB) { Y = topB; _vy = Math.Abs(_vy); }
                    else if (Y > botB) { Y = botB; _vy = -Math.Abs(_vy); }
                    exited = false; break;
                case Chaos.ChaosMotion.SideDrift:
                    X += _vx * ts * _frothDrift; Y = _startY + offset;
                    exited = _vx > 0 ? X > _right + Size : X < _left - Size; break;
                default:
                    switch (Motion)
                    {
                        case BubbleMotionStyle.SpiralIn:
                            // Reaching the core is an exit like floating off the top: never a pop (WPF :4250-4261).
                            _spiral = BubbleSpiralPath.Step(_spiral, _spiralR0, _spiralRadial, _spiralTurns, _spiralDir, ts);
                            PlaceOnSpiral();
                            MotionFade = _spiral.Fade;
                            return _spiral.Done ? Result.Missed : Result.Alive;
                        case BubbleMotionStyle.Rain:
                            Y += _speed * ts * _frothDrift;   // WPF :4264-4267
                            X = _startX + offset;
                            return Y > _bottom ? Result.Missed : Result.Alive;
                        default:
                            Y -= _speed * ts * _frothDrift; X = _startX + offset; exited = Y < _top; break;
                    }
                    break;
            }
            if (!exited) return Result.Alive;
            return Spec is { IsLive: true } ? GoOff(null) : Result.Missed;   // WPF :4212: a live that escapes detonates
        }

        private void PlaceOnSpiral()
        {
            X = _startX = _spiralCx + Math.Cos(_spiral.Angle) * _spiral.Radius - Size / 2.0;
            Y = _spiralCy + Math.Sin(_spiral.Angle) * _spiral.Radius - Size / 2.0;
        }
    }

    /// <summary>
    /// The plain ambient field of WPF BubbleService: the concurrent cap, the spawn cadence, the
    /// pop reward (lucky roll, daily XP bucket) and one logical step for every bubble. Not a
    /// singleton on purpose: the head owns one per run. UI-thread only.
    /// </summary>
    public sealed partial class AmbientBubbleField
    {
        /// <summary>WPF BeginAmbientHostIfEnabled (BubbleService.cs:864-870): the ambient host stands up when "Solid mode"
        /// is on OR the unified overlay renderer is (WPF Bubble.UseCompositor = App.CompositorEnabled; this head's shared
        /// host always exists, so the setting alone decides).</summary>
        public static bool HostWanted(AppSettings s) => s.BubbleSharedHost || s.UnifiedOverlayHost;

        /// <summary>WPF MaxAmbientBubbles (BubbleService.cs:36): 40 while the ambient host is latched, else 3.</summary>
        public static int Cap(bool hostLatched) => hostLatched ? 40 : 3;

        /// <summary>WPF _ambientHost: latched by the ambient game's Start from <see cref="HostWanted"/> and dropped by its
        /// Stop (BubbleService.cs:226, :853). A one-shot or a Chaos run never latches it, so a keyword bubble while the
        /// game is stopped caps at 3, as on WPF.</summary>
        public bool HostLatched;

        /// <summary>The cap in force now (WPF MaxAmbientBubbles).</summary>
        public int Cap() => Cap(HostLatched);

        /// <summary>WPF Start/RefreshFrequency: BubblesFrequency is per minute.</summary>
        public static TimeSpan SpawnInterval(int perMinute) => TimeSpan.FromMilliseconds(60000.0 / Math.Max(1, perMinute));

        /// <summary>WPF STEP_MS: the logical step gate (~30 fps).</summary>
        public const double StepMs = 30.0;

        public readonly List<AmbientBubble> Bubbles = new();
        public readonly Random Random;
        public AmbientBubbleField(Random? random = null) => Random = random ?? new Random();
        /// <summary>WPF SkillTreeService.cs:222 raises at the roll, even if the daily bucket is empty.</summary>
        public Action<int>? LuckyProc;
        /// <summary>WPF SetChaosFrozen: a held Chaos run's live bubbles do not move (a pop burst still plays).</summary>
        public bool HoldChaos;
        /// <summary>Freeze holds motion and fuses while allowing defuse channels and pop animations.</summary>
        public bool FreezeChaos;
        /// <summary>WPF BubbleService.cs:255,4323: 200 ms impact jitter in DIPs.</summary>
        public double FreezeVibrateRemainingMs;
        private double _freezePulsePhase;
        public double FreezeAuraOpacity => FreezeChaos ? 0.1125 + 0.0875 * Math.Sin(_freezePulsePhase) : 0;
        /// <summary>WPF SetChaosTimeScale (BubbleService.cs:257): the chaos slow-mo, clamped 0.05-1.
        /// Chaos bubbles only; ambient bubbles keep their pace.</summary>
        public double ChaosTimeScale { get => _chaosTimeScale; set => _chaosTimeScale = Math.Clamp(value, 0.05, 1.0); }
        private double _chaosTimeScale = 1.0;

        public void ClearFreezeVisuals()
        {
            FreezeVibrateRemainingMs = 0;
            _freezePulsePhase = 0;
            foreach (var bubble in Bubbles) bubble.FreezeOffsetX = bubble.FreezeOffsetY = 0;
        }
        /// <summary>WPF ChaosMouseHeld + CursorPx: the player's press, in global DIPs, for a defuse channel.</summary>
        public bool Held;
        public double CursorX = double.PositiveInfinity, CursorY = double.PositiveInfinity;
        public Action<AmbientBubble>? ChaosBrittleShattered;
        /// <summary>The wall clock a defuse hold is measured on (WPF DateTime.UtcNow); tests step it.</summary>
        public Func<DateTime> Clock = () => DateTime.UtcNow;
        /// <summary>A live chaos bubble went off (fuse-out, escape, or a broken hold: see BrokenReason).</summary>
        public Action<AmbientBubble>? ChaosDetonated;
        /// <summary>A live chaos bubble was snapped (held to the end, or swept).</summary>
        public Action<AmbientBubble>? ChaosDefused;
        public Action<AmbientBubble>? ChaosTeaseDenied;
        public Action<AmbientBubble>? ChaosTreatExpired;
        /// <summary>An ambient trigger bubble ran out its treat life and dissolves (WPF Dissolve, no streak cost).</summary>
        public Action<AmbientBubble>? AmbientTreatExpired;
        /// <summary>WPF BubbleService.cs:4454,1469: a plain ambient bubble (Spec == null) exited unpopped.</summary>
        public Action<AmbientBubble>? AmbientMissed;

        /// <summary>A press on a live bubble (WPF OnPlayerPress): starts its channel, or sets it off.</summary>
        public void PressLive(AmbientBubble b, bool canChannel, double cursorX, double cursorY)
        {
            if (HoldChaos) return;   // manual pause swallows every press
            Held = true; CursorX = cursorX; CursorY = cursorY;
            if (b.Press(canChannel, Clock()) == AmbientBubble.Result.Detonated) ChaosDetonated?.Invoke(b);
        }

        /// <summary>WPF DefuseAllLive: snap every live chaos bubble on the field (full pay).</summary>
        public void DefuseAllLive(Action<AmbientBubble>? onShielded = null)
        {
            foreach (var b in Bubbles.ToArray())
            {
                if (b.Popping || !b.IsLiveThreat) continue;
                if (b.Spec is { IsChaperoneLive: true } && b.Escort is { Popping: false } escort && Bubbles.Contains(escort))
                {
                    onShielded?.Invoke(b);
                    continue;
                }
                if (b.Snap()) ChaosDefused?.Invoke(b);
            }
        }

        public bool CanSpawn() => Bubbles.Count < Cap();

        /// <summary>WPF AwardAmbientPop's pure half: roll lucky (5% for 20x with the lucky_bubbles
        /// skill), draw 5 x multiplier from the daily bucket. A lucky roll that paid nothing gets the
        /// ordinary pop. Returns the XP to award; the head plays the sound and credits it.</summary>
        public int Pop(AmbientBubble b, AppSettings s)
        {
            if (b.Popping || b.ClaimedByAvatar) return 0;
            b.Popping = true;
            var multiplier = SkillTreeRules.HasSkill(s, "lucky_bubbles") && Random.NextDouble() < 0.05 ? 20 : 1;
            if (multiplier > 1) LuckyProc?.Invoke(multiplier);
            var paid = AmbientBubbleXp.Take(s, 5 * multiplier);
            b.Lucky = multiplier > 1 && paid > 0;
            // WPF BubbleService.cs:1105-1111: dry lucky rolls lose gold, boost respects FlashGlow,
            // and Perk effects Off is a plain pop with no burst (the XP above is paid either way).
            if (PerkEffectsRules.ShowsVisuals(s.PerkEffects))
                b.StartSparkles(Random, SkillTreeRules.GetSparkleBoostTier(s) > 0 && s.FlashGlowEnabled);
            return paid;
        }

        /// <summary>The topmost live, clickable bubble under a point on one screen, or null (WPF PopTopmostAt).</summary>
        public AmbientBubble? HitTest(int screen, double x, double y)
        {
            for (var i = Bubbles.Count - 1; i >= 0; i--)
            {
                var b = Bubbles[i];
                if (b.Screen == screen && b.Clickable && !b.Popping && !b.ClaimedByAvatar && b.Contains(x, y)) return b;
            }
            return null;
        }

        /// <summary>One logical step. Missed and finished bubbles are removed; returns the misses.
        /// Allocation-free.</summary>
        public int Step()
        {
            var missed = 0;
            var now = Clock();
            if (FreezeChaos) _freezePulsePhase += 0.18;
            for (var i = Bubbles.Count - 1; i >= 0; i--)
            {
                if (i >= Bubbles.Count) continue;   // a callback cleared the field
                var b = Bubbles[i];
                if (FreezeChaos && FreezeVibrateRemainingMs > 0 && b.Spec != null && !b.AmbientTrigger && !Safety.GentleVisuals.On)
                {
                    b.FreezeOffsetX = (Random.NextDouble() - 0.5) * 8;
                    b.FreezeOffsetY = (Random.NextDouble() - 0.5) * 8;
                }
                else b.FreezeOffsetX = b.FreezeOffsetY = 0;
                if (HoldChaos && b.Spec != null && !b.AmbientTrigger && !b.Popping) { b.CancelChannel(); continue; }
                if (b.Spec is { IsEscort: true } && b.OrbitTarget != null && !Bubbles.Contains(b.OrbitTarget))
                    b.OrbitTarget = null;
                if (FreezeChaos && b.Spec != null && !b.AmbientTrigger && !b.Popping && !b.Channeling) continue;
                var r = b.Step(Held, CursorX, CursorY, now, _chaosTimeScale);
                if (r == AmbientBubble.Result.Alive) continue;
                if (r == AmbientBubble.Result.Shattered) { ChaosBrittleShattered?.Invoke(b); continue; }
                if (r == AmbientBubble.Result.Detonated) { ChaosDetonated?.Invoke(b); continue; }
                if (r == AmbientBubble.Result.Defused) { ChaosDefused?.Invoke(b); continue; }
                if (r == AmbientBubble.Result.TeaseDenied) { ChaosTeaseDenied?.Invoke(b); continue; }
                if (r == AmbientBubble.Result.TreatExpired)
                {
                    // WPF: an ambient trigger bubble is built without _onTreatExpired, so only the run docks a streak.
                    if (b.AmbientTrigger) AmbientTreatExpired?.Invoke(b); else ChaosTreatExpired?.Invoke(b);
                    continue;
                }
                Bubbles.RemoveAt(i);
                if (r == AmbientBubble.Result.Missed)
                {
                    missed++;
                    if (b.Spec == null) AmbientMissed?.Invoke(b);
                    // WPF BubbleService.cs:4419: a Brittle drifting off intact is the dodge done right.
                    else if (b.Spec.IsBrittle && !b.AmbientTrigger) Chaos.ChaosVerbHints.MarkLearned("brittle");
                }
            }
            FreezeVibrateRemainingMs = Math.Max(0, FreezeVibrateRemainingMs - 32);
            return missed;
        }
    }

    /// <summary>The Bubble Pop control seam (WPF App.Bubbles): the engine and the card start,
    /// stop and re-time it; the head owns the surface. Unseeded = silent no-op.</summary>
    public static class CoreBubbles
    {
        public static volatile Action? StartAction;
        public static volatile Action? StopAction;
        public static volatile Action? RefreshFrequencyAction;
        /// <summary>The head's bubble field runs (WPF App.Bubbles.IsRunning, for the remote status).</summary>
        public static volatile Func<bool>? IsRunningProvider;
        public static bool IsRunning { get { try { return IsRunningProvider?.Invoke() ?? false; } catch { return false; } } }

        public static void Start() { try { StartAction?.Invoke(); } catch { } }
        public static void Stop() { try { StopAction?.Invoke(); } catch { } }
        public static void RefreshFrequency() { try { RefreshFrequencyAction?.Invoke(); } catch { } }
        /// <summary>WPF BubbleService.PauseAndClear / Resume: a minigame (bubble count) holds the field.
        /// Resume restarts only what Pause stopped, and never after a Stop.</summary>
        public static volatile Action? PauseAction, ResumeAction;
        public static void Pause() { try { PauseAction?.Invoke(); } catch { } }
        public static void Resume() { try { ResumeAction?.Invoke(); } catch { } }
    }
}
