using System;
using System.Windows;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Services.PrizeCounter;

/// <summary>The counter window: a <see cref="ChaosWebViewHost"/>, exactly as the game doors always had it.</summary>
internal sealed class WindowCounterSurface : ICounterSurface
{
    private readonly ChaosWebViewHost _host;

    public WindowCounterSurface(ChaosWebViewHost host) => _host = host;

    public Window? Window => _host.Window;
    object? ICounterSurface.Window => _host.Window;
    public bool IsReady => _host.IsReady;
    public bool IsForeground => _host.IsForeground;
    public void NavigatePage(string url, Action ready, Action<JObject> message) => _host.NavigatePage(url, ready, message);
    public void Post(object msg) => _host.Post(msg);
    public void FocusWeb() => _host.FocusWeb();
    public void Close(bool animate) => _host.Dispose();
}
