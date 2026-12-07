using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Controls.Billboard;
using ConditioningControlPanel.Avalonia.Controls.Super;
using ConditioningControlPanel.Avalonia.Possession;
using ConditioningControlPanel.Services.Super;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Verifies static brushes, pens, drawings and geometries survive off-dispatcher init and render on the UI thread.</summary>
public sealed class StaticBrushThreadTests
{
    internal sealed record CollectedResources(List<IBrush> Brushes, List<IPen> Pens, List<Drawing> Drawings, List<Geometry> Geometries);

    internal static CollectedResources CollectStaticResourcesOffDispatcher(params Type[] types)
    {
        var brushes = new List<IBrush>();
        var pens = new List<IPen>();
        var drawings = new List<Drawing>();
        var geometries = new List<Geometry>();
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                foreach (var type in types)
                    foreach (var field in type.GetFields(flags))
                        Harvest(field.GetValue(null), brushes, pens, drawings, geometries);
            }
            catch (Exception ex) { failure = ex; }
        }) { IsBackground = true, Name = "StaticBrushOffDispatcherProbe" };
        thread.Start();
        thread.Join();
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        return new CollectedResources(brushes, pens, drawings, geometries);
    }

    private static void Harvest(object? value, List<IBrush> brushes, List<IPen> pens, List<Drawing> drawings, List<Geometry> geometries)
    {
        switch (value)
        {
            case null: return;
            case IBrush b: brushes.Add(b); return;
            case IPen p: pens.Add(p); return;
            case Drawing d: drawings.Add(d); return;
            case Geometry g: geometries.Add(g); return;
            case IDictionary dict:
                foreach (var v in dict.Values) Harvest(v, brushes, pens, drawings, geometries);
                return;
            case IEnumerable seq when value is not string:
                foreach (var item in seq) Harvest(item, brushes, pens, drawings, geometries);
                return;
        }
    }

    internal static void RenderCollectedOnDispatcher(CollectedResources resources, Func<Control[]>? createControls = null) =>
        AvaloniaTestDispatcher.Run(() =>
        {
            var host = new StackPanel();
            host.Children.Add(new ResourceProbeControl(resources) { Width = 32, Height = 32 });
            if (createControls != null)
                foreach (var control in createControls()) host.Children.Add(control);
            var window = new Window { Width = 360, Height = 760, Content = host };
            window.Show();
            try { HeadlessRendering.RenderLiveTree(window); }
            finally { window.Close(); }
        });

    private sealed class ResourceProbeControl(CollectedResources resources) : Control
    {
        public override void Render(DrawingContext context)
        {
            base.Render(context);
            var rect = new Rect(0, 0, 16, 16);
            var (a, b) = (new Point(0, 0), new Point(16, 16));
            foreach (var brush in resources.Brushes) context.DrawRectangle(brush, null, rect);
            foreach (var pen in resources.Pens) context.DrawLine(pen, a, b);
            foreach (var drawing in resources.Drawings) drawing.Draw(context);
            foreach (var geometry in resources.Geometries) context.DrawGeometry(Brushes.White, null, geometry);
        }
    }

    [Fact]
    public void PartA_ControlsAndSuper_StaticBrushesReadOffDispatcherThenRenderedOnDispatcher()
    {
        AvaloniaTestDispatcher.Run(ShellTestPlatform.Ensure);
        var collected = CollectStaticResourcesOffDispatcher(
            typeof(SuperBox), typeof(SuperCorner), typeof(ChasterRailChip), typeof(ChasterReceiptView),
            typeof(GazeCursorTrailControl), typeof(LanguageFlag), typeof(DiscordHouseArt),
            typeof(WebAppHouseArt), typeof(RemixHouseArt), typeof(WheelArtView), typeof(EmberAttribution));
        Assert.NotEmpty(collected.Brushes);
        Assert.NotEmpty(collected.Pens);
        // Lazy Drawing/Geometry caches may already be filled by an earlier UI-thread render; the probe draws them either way.
        RenderCollectedOnDispatcher(collected, () => new Control[]
        {
            new SuperBox { Kind = SuperEffect.Scrawl },
            new SuperCorner(SuperEffect.Scrawl, bottomRight: false),
            new WheelArtView { Width = 160, Height = 100 },
            new ChasterRailChip { Width = 72 },
            new DiscordHouseArt { Width = 160, Height = 100 },
            new WebAppHouseArt { Width = 160, Height = 100 },
            new RemixHouseArt { Width = 160, Height = 100 },
        });
    }
}
