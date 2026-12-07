using System;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Dares;

namespace ConditioningControlPanel.Avalonia.Views.Dialogs.Dares;

/// <summary>Sample bets for the cards' render constructors (--render-all). Internal, and every press answers Off,
/// so no production caller can stake or pay through it.</summary>
internal static class DareRenderSample
{
    private static readonly DateTimeOffset At = new(2026, 11, 28, 20, 0, 0, TimeSpan.Zero);
    internal static readonly DareFriend Moth = new("render-moth", "Moth", null);

    /// <summary>I lost a pics bet and owe 20 min Lock.</summary>
    internal static readonly DareBet Debt = new("render-debt", DareSide.To, Moth, DareType.Cant, new(DareKind.Pics, "5"),
        DareDeadline.Today, At, false, new(DareStakeKind.Sp, 50), new(DareStakeKind.Lock, 20), Array.Empty<DareSeal>(),
        DareState.Settled, DareSide.From, 5, 2, null, null, new(DareDebtState.Owed, false, false), At, At, At, null);

    /// <summary>Moth bets I can't watch 30 minutes; it waits on me.</summary>
    internal static readonly DareBet Offer = new("render-offer", DareSide.To, Moth, DareType.Cant, new(DareKind.Minutes, "30"),
        DareDeadline.Today, At.AddHours(3), false, new(DareStakeKind.Sp, 50), new(DareStakeKind.Sp, 50), Array.Empty<DareSeal>(),
        DareState.Sent, null, 0, 0, null, null, null, At, null, null, null);

    internal static readonly IDaresService Service = new Sample();

    private sealed class Sample : IDaresService
    {
        public event Action? Changed { add { } remove { } }
        public DaresSnapshot Snapshot { get; } = new(true, new DaresMe(null, true, true, 0), new[] { Debt, Offer });
        public bool IsPreview => true;
        public Task RefreshAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<DareCreateOutcome> CreateAsync(string friendId, DareSlip slip, CancellationToken ct = default) =>
            Task.FromResult(new DareCreateOutcome(DareCreateStatus.Off));
        public Task<DareActResult> ActAsync(string betId, DareOp op, CancellationToken ct = default) => Task.FromResult(DareActResult.Off);
    }
}
