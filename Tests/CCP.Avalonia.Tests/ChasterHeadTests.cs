using System;
using System.Collections.Generic;
using System.IO;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.Chaster;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class ChasterHeadTests
{
    [Theory]
    [InlineData("melt", "melt")]
    [InlineData("emi3", CircesTab.JackpotEventId)]
    [InlineData("other", null)]
    public void SlotLineMapsToTheTabRow(string line, string? row)
    {
        Assert.Equal(row, ChasterHead.SlotLineRow(line));
    }

    [Fact]
    public void SlotLandedEmi3WipesABookedTab()
    {
        var directory = Directory.CreateTempSubdirectory("ccp-chaster-slot-");
        var previousService = ChasterHead.Service;
        try
        {
            using var client = new ChasterClient();
            using var chaster = new ChasterService(client, new MemoryTokens(), Path.Combine(directory.FullName, "tab.json"),
                () => new ChasterOptions(true, null, new HashSet<string> { "melt" }));
            ChasterHead.Service = chaster;

            var bookings = new List<string>();
            chaster.Booked += (row, _) => bookings.Add(row);
            ChasterHead.SlotLanded("melt");
            Assert.True(chaster.BalanceSeconds > 0);
            Assert.Equal(new[] { "melt" }, bookings);

            var balance = chaster.BalanceSeconds;
            ChasterHead.SlotLanded("other");
            Assert.Equal(balance, chaster.BalanceSeconds);

            chaster.Booked += (_, _) => throw new InvalidOperationException("Booking listener failed.");
            ChasterHead.SlotLanded("emi3");
            Assert.Equal(0, chaster.BalanceSeconds);
            Assert.Equal(new[] { "melt", CircesTab.JackpotEventId }, bookings);
        }
        finally
        {
            ChasterHead.Service = previousService;
            directory.Delete(recursive: true);
        }
    }

    private sealed class MemoryTokens : IChasterTokenStore
    {
        private ChasterStoredTokens? _tokens = new("access", "refresh", DateTime.UtcNow.AddHours(1));

        public ChasterStoredTokens? Read() => _tokens;
        public void Write(ChasterStoredTokens tokens) => _tokens = tokens;
        public void Clear() => _tokens = null;
    }
}
