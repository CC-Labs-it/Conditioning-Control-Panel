using System;
using System.IO;
using System.Net;
using System.Net.Http;
using ConditioningControlPanel.Services;
using System.Threading.Tasks;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Models;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class AccountSeedTests
{
    private static string StudioShelf(string? account) =>
        ProfileStudioDraft.FileFor(ProfileEquipSync.RecoveryRootForTests!, account);

    private static ProfileStudioDraft ReadStudioDraft(string? account)
    {
        var draft = new ProfileStudioDraft(StudioShelf(account));
        draft.Load(c => c);
        return draft;
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    [InlineData(false, 1)]
    public void StudioRecovery_GuestLookAndResetStayOnTheOfflineShelf(bool reset, int revision) =>
        WithFreshInstall(() => WithEquipWire(async wire =>
    {
        var s = CoreSettings.Current;
        var guest = new ProfileCosmetics { BannerId = "bambi_arcade" };
        s.UnifiedId = CoreAccount.UnifiedUserId = null;
        ProfileEquipSync.SavedLook(new ProfileCosmetics(), guest);
        if (reset) ProfileEquipSync.SavedLook(guest, new ProfileCosmetics());
        SignIn("acct b", null);
        wire.Reply = _ => Task.FromResult(Response(StudioAnswer("lock_vault", revision)));
        await ProfileEquipSync.PullOnceAsync();
        Assert.Equal(HttpMethod.Get, Assert.Single(wire.Seen).Method);
        // Revision zero leaves the legacy loadout in charge of the banner.
        Assert.Equal(revision == 0 ? null : "lock_vault", s.ProfileCosmetics.BannerId);
        Assert.False(s.ProfileStudioPushOwed);
        Assert.Null(ReadStudioDraft("acct b").Recovery);
        var local = ReadStudioDraft(null).Recovery;
        Assert.NotNull(local);
        Assert.Equal(reset ? null : "bambi_arcade", local.BannerId);
    }));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StudioRecovery_OfflineEditAfterLogoutSurvivesSignInToDifferentAccount(bool reset) =>
        WithFreshInstall(() => WithEquipWire(async wire =>
    {
        SignIn("acct a", null);
        await AccountSeed.Logout();
        Assert.Equal("acct a", AccountSeed.LastKnownUnifiedId);
        var guest = new ProfileCosmetics { BannerId = "bambi_arcade" };
        ProfileEquipSync.SavedLook(new ProfileCosmetics(), guest);
        if (reset) ProfileEquipSync.SavedLook(guest, new ProfileCosmetics());

        LoginDialog.ClearIfOtherAccount("acct b");
        SignIn("acct b", null);
        var local = ReadStudioDraft(null).Recovery;
        Assert.NotNull(local);
        Assert.Equal(reset ? null : "bambi_arcade", local.BannerId);
        Assert.Null(ReadStudioDraft("acct a").Recovery);
        Assert.Null(ReadStudioDraft("acct b").Recovery);
        Assert.False(CoreSettings.Current.ProfileStudioPushOwed);
        Assert.True(CoreSettings.Current.ProfileCosmetics.IsEmpty);
        Assert.Empty(wire.Seen);
    }));

    [Theory]
    [InlineData(404)]
    [InlineData(401)]
    [InlineData(0)]
    public void StudioRecovery_ExpiredSessionDetachesTheAccountBeforeAGuestEdit(int status) =>
        WithFreshInstall(() => WithEquipWire(async wire =>
    {
        var s = CoreSettings.Current;
        SignIn("acct a", null);
        s.ProfileEquipAccount = "acct a";
        s.ProfileStudioRevision = 18;
        s.ProfileStudioPushOwed = true;
        s.ProfileCosmetics = new ProfileCosmetics { BannerId = "lock_vault" };
        if (status == 0)
        {
            s.AuthToken = null;
            CoreAccount.UnifiedUserId = null;
            AccountSeed.RestoreSession();
        }
        else await AccountSeed.ValidateRestoredSessionAsync(new V2AuthService(() => s, new Answer((HttpStatusCode)status, status == 404 ? """{"error":"user_not_found"}""" : """{"error":"invalid_auth_token"}""")));
        Assert.Null(ProfileEquipSync.StudioAccount);
        Assert.Null(s.ProfileEquipAccount);
        Assert.True(s.ProfileCosmetics.IsEmpty);
        Assert.Equal(0, s.ProfileStudioRevision);
        Assert.Equal("lock_vault", ReadStudioDraft("acct a").Recovery?.BannerId);

        ProfileEquipSync.SavedLook(s.ProfileCosmetics, new ProfileCosmetics { BannerId = "bambi_arcade" });
        LoginDialog.ClearIfOtherAccount("acct a");
        Assert.Equal("bambi_arcade", ReadStudioDraft(null).Recovery?.BannerId);
        Assert.False(s.ProfileStudioPushOwed);
        Assert.Empty(wire.Seen);
    }));

    [Theory]
    [InlineData("logout")]
    [InlineData("switch")]
    [InlineData("expired")]
    public void StudioRecovery_LeavingKeepsAnExplicitLocalChoiceAndNeverReplaysTheWrite(string door) =>
        WithFreshInstall(() => WithEquipWire(async wire =>
    {
        var s = CoreSettings.Current;
        SignIn("acct a", null);
        s.OfflineMode = true;
        ProfileEquipSync.SavedLook(s.ProfileCosmetics, new ProfileCosmetics
        {
            BannerId = "bambi_arcade", AvatarDeco = "bambi_silk_bow",
            DecoTransform = new CosmeticTransform { X = .25 }
        });
        s.OfflineMode = false;
        if (door == "logout") await AccountSeed.Logout();
        else
        {
            if (door == "expired")
            {
                s.UnifiedId = CoreAccount.UnifiedUserId = null;
                s.PlayerLevel = 30;
            }
            LoginDialog.ClearIfOtherAccount("acct b");
            if (door == "expired") Assert.Equal(30, s.PlayerLevel);
        }

        Assert.True(s.ProfileCosmetics.IsEmpty);
        Assert.False(s.ProfileStudioPushOwed);
        Assert.False(s.ProfileEquipPushOwed);
        Assert.Null(ReadStudioDraft("acct b").Recovery);
        Assert.Null(ReadStudioDraft(null).Recovery);
        var recovery = ReadStudioDraft("acct a").Recovery;
        Assert.Equal("bambi_arcade", recovery?.BannerId);
        Assert.Equal(.25, recovery!.DecoTransform!.X);

        SignIn("acct a", null);
        wire.Reply = _ => Task.FromResult(Response(StudioAnswer("lock_vault", 5)));
        await ProfileEquipSync.PullOnceAsync();
        Assert.Equal(HttpMethod.Get, Assert.Single(wire.Seen).Method);
        Assert.Equal("lock_vault", s.ProfileCosmetics.BannerId);
        Assert.Equal(5, s.ProfileStudioRevision);
        Assert.Equal("bambi_arcade", ReadStudioDraft("acct a").Recovery?.BannerId);
    }));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StudioRecovery_ProviderSwitchDetachesThePreviousLookEvenOnAFailedRead(bool pending) =>
        WithFreshInstall(() => WithEquipWire(async wire =>
    {
        SaveStudioOffline("bambi_arcade");
        if (!pending)
        {
            var s = CoreSettings.Current;
            s.ProfileStudioRevision = 4;
            s.ProfileStudioPushOwed = s.ProfileEquipPushOwed = false;
        }
        SignIn("acct b", null);
        Assert.False(await AccountSeed.LoadProfileAsync());
        Assert.True(CoreSettings.Current.ProfileCosmetics.IsEmpty);
        Assert.False(CoreSettings.Current.ProfileStudioPushOwed);
        Assert.Equal(0L, CoreSettings.Current.ProfileStudioRevision);
        Assert.Equal(pending ? "bambi_arcade" : null, ReadStudioDraft("acct a").Recovery?.BannerId);
        Assert.Null(ReadStudioDraft("acct b").Recovery);
        Assert.Empty(wire.Seen);
    }));

    [Fact]
    public void StudioRecovery_DeletionRemovesThisAccountAndRejectsLateConflicts() =>
        WithFreshInstall(() => WithEquipWire(async wire =>
    {
        SignIn("acct a", null);
        foreach (var id in new[] { "acct a", "acct b" })
        {
            var look = new ProfileCosmetics { BannerId = "drone_bay" };
            var draft = ReadStudioDraft(id);
            draft.Store(look);
            draft.Save();
            ProfileStudioRecovery.Store(StudioShelf(id), look);
        }
        SaveStudioOffline("bambi_arcade");
        var hold = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        wire.Reply = _ => hold.Task;
        var pending = ProfileEquipSync.PullOnceAsync();
        Assert.Single(wire.Seen);
        await AccountSeed.Logout(accountDeleted: true);
        hold.SetResult(Response(StudioAnswer("lock_vault", 1, conflict: true)));
        await pending;

        Assert.Empty(ReadStudioDraft("acct a").Shelf);
        Assert.Null(ReadStudioDraft("acct a").Recovery);
        Assert.Equal("drone_bay", Assert.Single(ReadStudioDraft("acct b").Shelf).BannerId);
        Assert.Equal("drone_bay", ReadStudioDraft("acct b").Recovery?.BannerId);
    }));

    [Fact]
    public void StudioRecovery_UnwritableDiskKeepsLogoutAvailableAndIsolatesSessionCopy() =>
        WithFreshInstall(() => WithEquipWire(async wire =>
    {
        SignIn("acct a", null);
        File.WriteAllText(Path.GetDirectoryName(StudioShelf("acct a"))!, "blocked");
        SaveStudioOffline("bambi_arcade");
        await AccountSeed.Logout();
        Assert.Null(CoreSettings.Current.UnifiedId);
        Assert.Equal("bambi_arcade", ReadStudioDraft("acct a").Recovery?.BannerId);
        Assert.Null(ReadStudioDraft("acct b").Recovery);
        ProfileStudioRecovery.DeleteAccount(StudioShelf("acct a"));
        Assert.Null(ReadStudioDraft("acct a").Recovery);
        Assert.Empty(wire.Seen);
    }));
}

public sealed class ProfileStudioRecoveryTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ccp-studio-recovery-");
    private string ShelfFile => ProfileStudioDraft.FileFor(_root.FullName, "acct");
    public void Dispose() => _root.Delete(recursive: true);

    private ProfileStudioDraft Open()
    {
        var draft = new ProfileStudioDraft(ShelfFile);
        draft.Load(c => { c.FrameId = null; return c; });
        return draft;
    }

    [Fact]
    public void RecoveryIsValidatedAndRemovableWithoutConsumingSlotsOrBypassingUndo()
    {
        var draft = Open();
        for (int i = 0; i < ProfileStudioDraft.Capacity; i++)
            draft.Store(new ProfileCosmetics { BannerId = "banner" + i });
        draft.Save();
        var look = new ProfileCosmetics { BannerId = "drone_bay", FrameId = "expired" };
        ProfileStudioRecovery.Store(ShelfFile, look);
        look.BannerId = "changed";
        draft = Open();
        Assert.Equal("drone_bay", draft.Recovery?.BannerId);
        Assert.Null(draft.Recovery!.FrameId);
        Assert.False(draft.CanStore(draft.Recovery));
        draft.Record(look);
        draft.RemoveRecovery();
        Assert.True(draft.Record(look));
        Assert.NotNull(Open().Recovery);
        draft.Move(false);
        Assert.NotNull(draft.Recovery);
        draft.Move(true);
        Assert.Null(draft.Recovery);
        draft.Save();
        var saved = Open();
        Assert.Null(saved.Recovery);
        Assert.Equal(ProfileStudioDraft.Capacity, saved.Shelf.Length);
    }

    [Fact]
    public void SavingAnOlderRemovalCannotEraseANewerExplicitClear()
    {
        ProfileStudioRecovery.Store(ShelfFile, new ProfileCosmetics { BannerId = "drone_bay" });
        var draft = Open();
        draft.RemoveRecovery();
        ProfileStudioRecovery.Store(ShelfFile, new ProfileCosmetics());
        draft.Save();
        Assert.True(Open().Recovery?.IsEmpty);
    }
}
