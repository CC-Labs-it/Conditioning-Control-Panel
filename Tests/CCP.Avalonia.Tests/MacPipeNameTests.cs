using System;
using System.IO;
using System.Text;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class MacPipeNameTests
{
    [Fact]
    public void DarwinPipeNamesFitWithLongProfilesAndKeepRolesSeparate()
    {
        const string prefix = "/var/folders/ab/012345678901234567890123456789/T/CoreFxPipe_";
        var user = new string('é', 64);
        var profile = "_test_" + new string('a', 32);
        var show = SingleInstance.MacPipeName(user, profile, false);
        var unowned = SingleInstance.MacPipeName(user, profile, true);
        Assert.Equal(show, SingleInstance.MacPipeName(user, profile, false));
        Assert.NotEqual(show, SingleInstance.MacPipeName(user + "X", profile, false));
        Assert.NotEqual(show, SingleInstance.MacPipeName(user, profile + "X", false));
        Assert.NotEqual(show, SingleInstance.MacPipeName(user + "_", profile[1..], false));
        Assert.NotEqual(show, unowned);
        Assert.True(Encoding.UTF8.GetByteCount(prefix + show) < 104);
        Assert.True(Encoding.UTF8.GetByteCount(prefix + unowned) < 104);
        if (!OperatingSystem.IsMacOS()) return;
        Assert.Equal(SingleInstance.MacPipeName(Environment.UserName, profile, false), SingleInstance.ShowPipe(profile));
        Assert.Equal(SingleInstance.MacPipeName(Environment.UserName, profile, true), SingleInstance.UnownedPipe(profile));
        Assert.True(Encoding.UTF8.GetByteCount(Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + SingleInstance.UnownedPipe(profile))) < 104);
    }
}
