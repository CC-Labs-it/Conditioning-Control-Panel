using ConditioningControlPanel.Avalonia.Views.Dialogs;
using Xunit;
using A = ConditioningControlPanel.Avalonia.Views.Dialogs.LoginDialog.NameCheckAnswer;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Review F1 (hotfix row B21): the name step after sign-in showed every answer that was not a 200 as "already taken",
/// and the server answers a second check inside 5 seconds with 429 + retry_after. The answer is now read three ways
/// (plus busy): only the server's own "no" is "taken", and Confirm is enabled only on "available".
/// </summary>
public sealed class NameCheckAnswerTests
{
    [Fact]
    public void A_200_answer_says_free_or_taken()
    {
        Assert.Equal((A.Available, 0), LoginDialog.ReadNameCheck(200, "{\"available\":true}"));
        Assert.Equal((A.Taken, 0), LoginDialog.ReadNameCheck(200, "{\"available\":false,\"error\":\"This name is already taken\"}"));
    }

    [Fact]
    public void A_busy_server_is_never_taken_and_waits_its_retry_after()
    {
        Assert.Equal((A.Busy, 5), LoginDialog.ReadNameCheck(429, "{\"error\":\"cooldown\",\"retry_after\":5}"));
        Assert.Equal((A.Busy, 3), LoginDialog.ReadNameCheck(429, "{\"retry_after\":3}"));
        // The v2 check answers 429 with {available:false} and no retry_after: still busy, never "taken".
        Assert.Equal((A.Busy, 5), LoginDialog.ReadNameCheck(429, "{\"available\":false}"));
        Assert.Equal((A.Busy, 5), LoginDialog.ReadNameCheck(429, ""));
        Assert.Equal((A.Busy, 5), LoginDialog.ReadNameCheck(429, "not json"));
        Assert.Equal((A.Busy, 10), LoginDialog.ReadNameCheck(429, "{\"retry_after\":600}"));
        Assert.Equal((A.Busy, 1), LoginDialog.ReadNameCheck(429, "{\"retry_after\":0}"));
        Assert.Equal((A.Busy, 1), LoginDialog.ReadNameCheck(429, "{\"retry_after\":-4}"));
        Assert.Equal((A.Busy, 5), LoginDialog.ReadNameCheck(429, "{\"retry_after\":\"soon\"}"));
    }

    [Fact]
    public void Only_a_400_that_says_available_false_is_taken()
    {
        Assert.Equal((A.Taken, 0), LoginDialog.ReadNameCheck(400, "{\"available\":false,\"error\":\"Display name must be 3-20 characters\"}"));
        Assert.Equal((A.Failed, 0), LoginDialog.ReadNameCheck(400, "{\"error\":\"bad\"}"));
    }

    [Theory]
    [InlineData(500, "{\"error\":\"Failed\"}")]
    [InlineData(502, "")]
    [InlineData(401, "{\"error\":\"Authorization header required\"}")]
    [InlineData(503, "{\"available\":false}")]
    [InlineData(200, "")]
    [InlineData(200, "{}")]
    [InlineData(200, "<html>")]
    public void Anything_else_could_not_check(int status, string body)
        => Assert.Equal((A.Failed, 0), LoginDialog.ReadNameCheck(status, body));

    [Fact]
    public void Busy_answers_are_waited_out_for_about_a_minute_at_most()
        => Assert.InRange(LoginDialog.NameCheckBusyRounds, 1, 12);
}
