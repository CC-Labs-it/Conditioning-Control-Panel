using System;
using ConditioningControlPanel.Services.Chaster;

namespace ConditioningControlPanel.Services
{
    // Natasha's favourite on the ambient field: the bubble half of WPF Services/BubbleService.cs
    // (Bubble.MarkNatasha :3056, BeginResist :2948, TickResist :2959, EndResist :2986, CompleteResist :2996,
    // PopByClick / PopByGaze :4796-4821). The rules (roll, hold machine, colours, blink) are Core
    // NatashasFavourite; this keeps one bubble's state, and the head asks it.
    public sealed partial class AmbientBubble
    {
        private long _resistStartMs;

        /// <summary>Dealt to Natasha at spawn: a faint red wash and halo, a press starts a hold.</summary>
        public bool IsNatasha { get; private set; }

        /// <summary>Who ended this red bubble (WPF _natashaCause): only <see cref="NatashasFavourite.PopCause.Player"/>
        /// and <see cref="NatashasFavourite.PopCause.Resisted"/> ever book, see <see cref="NatashasFavourite.RowFor"/>.</summary>
        public NatashasFavourite.PopCause NatashaCause { get; private set; } = NatashasFavourite.PopCause.Programmatic;

        /// <summary>A press is being held on this red bubble right now (WPF IsResisting).</summary>
        public bool Resisting { get; private set; }

        /// <summary>0..1, how full the mint ring is (WPF _resistProgress).</summary>
        public double ResistProgress { get; private set; }

        /// <summary>WPF _channelScale under a hold: the bubble shrinks inside the ring.</summary>
        public double ResistScale => Resisting ? 1.0 - NatashasFavourite.HoldShrink * ResistProgress : 1.0;

        /// <summary>Seconds of breathing life, the clock the red blink runs on (WPF _timeAlive).</summary>
        public double TimeAlive => _timeAlive;

        /// <summary>WPF Bubble.MarkNatasha: called right after construction. Never on a chaos bubble.</summary>
        public void MarkNatasha()
        {
            if (Spec != null && !AmbientTrigger) return;
            IsNatasha = true;
        }

        /// <summary>WPF BeginResist: the player pressed the red bubble; the hold starts now.</summary>
        public bool BeginResist(long nowMs)
        {
            if (!IsNatasha || Popping || Resisting || ClaimedByAvatar) return false;
            Resisting = true;
            _resistStartMs = nowMs;
            ResistProgress = 0;
            return true;
        }

        /// <summary>WPF TickResist's judgement: one tick of the hold. <see cref="NatashasFavourite.HoldStep.Holding"/>
        /// fills the ring; <see cref="NatashasFavourite.HoldStep.SlidOff"/> ends the hold and it floats on;
        /// <see cref="NatashasFavourite.HoldStep.Resisted"/> deflates it (the caller books the credit);
        /// <see cref="NatashasFavourite.HoldStep.Popped"/> ends the hold and the caller pops it as the player's click.</summary>
        public NatashasFavourite.HoldStep StepResist(long nowMs, bool released, bool onBubble)
        {
            if (!Resisting) return NatashasFavourite.HoldStep.SlidOff;
            double heldMs = nowMs - _resistStartMs;
            var step = NatashasFavourite.StepHold(heldMs, released, onBubble);
            switch (step)
            {
                case NatashasFavourite.HoldStep.Holding:
                    ResistProgress = NatashasFavourite.HoldProgress(heldMs);
                    break;
                case NatashasFavourite.HoldStep.Resisted:
                    CompleteResist();
                    break;
                default:
                    EndResist();
                    break;
            }
            return step;
        }

        /// <summary>WPF EndResist: the hold stops without an end (let go early, slid off, the press was lost).</summary>
        public void EndResist()
        {
            Resisting = false;
            ResistProgress = 0;
        }

        /// <summary>WPF CompleteResist: the ring filled; it shrinks away (the defuse deflate, no burst, no XP).</summary>
        private void CompleteResist()
        {
            _heldScale = ResistScale;   // WPF keeps _channelScale: the deflate starts from the shrunken bubble
            Resisting = false;
            ResistProgress = 0;
            if (Popping) return;
            Popping = Deflating = true;
            NatashaCause = NatashasFavourite.PopCause.Resisted;
        }

        /// <summary>WPF PopByClick / PopByGaze: run <paramref name="pop"/> as the player's own pop. The cause
        /// stays the player's only when that pop landed (it was not already popping and is popping now).</summary>
        public void PopAsPlayer(Action<AmbientBubble> pop)
        {
            bool wasPopping = Popping;
            var priorCause = NatashaCause;
            NatashaCause = NatashasFavourite.PopCause.Player;
            pop(this);
            if (wasPopping || !Popping) NatashaCause = priorCause;   // it did not land: nothing was the player's
        }
    }
}
