// PORTED from ConditioningControlPanel/App.xaml.cs (the VR remote block after Lockdown starts, 7.4.7). The services are
// Core's (CCP.Core/Vr, lane zvr); this head builds them, hooks Lockdown, the bridge's HypnoTube page (MainShellWindow.Vr.Bridge.cs)
// and the minute beat. VrBridgeNet refuses a sandbox run (CCP_USERDATA_DIR) by design, so a sandbox never opens the bridge.

using System;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Vr;

namespace ConditioningControlPanel.Avalonia
{
    public partial class App
    {
        /// <summary>WPF App.xaml.cs: VrService.CreateDefault, Attach(Lockdown), the bridge over the in-app page reader,
        /// StartBridgeLife and the day's index. Never fatal.</summary>
        private static void StartVr(LockdownService? lockdown)
        {
            try
            {
                var vr = VrService.CreateDefault();
                Vr = vr;
                VrService.Current = vr;
                VrIndexService.CatalogueProvider = () => CatalogueLookup;
                vr.Attach(lockdown);
                // The home bridge (BRIEF-VRFIRST): it runs while the app is open, signed in with Prime and a headset is
                // paired, and reads videos through the VR page's visible, muted HypnoTube panel.
                vr.Bridge = VrBridgeHost.CreateDefault(new VrBridgeSources((id, ct) =>
                    Views.Windows.MainShellWindow.Current is { } shell
                        ? shell.ResolveVrVideoAsync(id, ct)
                        : System.Threading.Tasks.Task.FromResult<CCP.Core.Vr.VrVideoInfo?>(null)));
                vr.Bridge.Stopped += () => Views.Windows.MainShellWindow.Current?.OnVrBridgeStopped();
                vr.StartBridgeLife();
                _ = vr.Index.RefreshAsync();
            }
            catch (Exception ex) { Serilog.Log.Warning(ex, "VR remote failed to start (non-fatal)"); }
        }
    }
}
