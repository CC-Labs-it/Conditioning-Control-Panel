using System;
using System.Collections.Generic;
using Avalonia.Logging;
using Avalonia.OpenGL;
using ConditioningControlPanel.Avalonia.Platform;
using Serilog.Core;
using Serilog.Events;
using LogEventLevel = Avalonia.Logging.LogEventLevel;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// 2026-12-07, candidate 1207 on the owner's CachyOS: with video memory full, glXMakeContextCurrent failed on every
/// render tick and Avalonia logged the full stack each time (41,592 in two minutes). The sink keeps the first stack,
/// then at most one Serilog warning a minute with the count, the window sizes and the software-rendering hint.
/// </summary>
public sealed class RenderLoopStormSinkTests
{
    private const string Template = "Exception in render loop: {Error}";

    private sealed class Inner : ILogSink
    {
        public readonly List<string> Logged = new();
        public bool IsEnabled(LogEventLevel level, string area) => level >= LogEventLevel.Warning;
        public void Log(LogEventLevel level, string area, object? source, string messageTemplate) => Logged.Add(messageTemplate);
        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
            => Logged.Add(messageTemplate);
    }

    private sealed class Capture : ILogEventSink
    {
        public readonly List<LogEvent> Events = new();
        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }

    [Fact]
    public void A_gl_failure_every_tick_keeps_one_stack_and_warns_once_a_minute()
    {
        var inner = new Inner();
        var capture = new Capture();
        using var log = new Serilog.LoggerConfiguration().WriteTo.Sink(capture).CreateLogger();
        var now = TimeSpan.FromSeconds(100);
        var sink = new RenderLoopStormSink(inner, () => log, () => now, () => "3328x1872 x5, 2145x1294", a => a());
        var gl = new OpenGlException("glXMakeContextCurrent failed ");

        for (int i = 0; i < 430; i++) { sink.Log(LogEventLevel.Error, "Visual", null, Template, gl); now += TimeSpan.FromMilliseconds(2); }

        Assert.Single(inner.Logged);   // the first stack reaches the trace log, the other 429 do not
        var first = Assert.Single(capture.Events);
        Assert.Equal(Serilog.Events.LogEventLevel.Warning, first.Level);
        Assert.Equal(1L, ((ScalarValue)first.Properties["Count"]).Value);
        Assert.Contains("CCP_X11_RENDERING=software", first.RenderMessage());
        Assert.Contains("3328x1872 x5", first.RenderMessage());

        now += RenderLoopStormSink.Interval;   // a minute on: the next failure reports the ones held back
        sink.Log(LogEventLevel.Error, "Visual", null, Template, gl);
        Assert.Single(inner.Logged);
        Assert.Equal(2, capture.Events.Count);
        Assert.Equal(430L, ((ScalarValue)capture.Events[1].Properties["Count"]).Value);
    }

    [Fact]
    public void Other_events_pass_through_untouched()
    {
        var inner = new Inner();
        var capture = new Capture();
        using var log = new Serilog.LoggerConfiguration().WriteTo.Sink(capture).CreateLogger();
        var sink = new RenderLoopStormSink(inner, () => log, () => TimeSpan.Zero, () => "", a => a());

        for (int i = 0; i < 3; i++)
        {
            sink.Log(LogEventLevel.Error, "Visual", null, Template, new InvalidOperationException("not GL"));
            sink.Log(LogEventLevel.Warning, "Binding", null, "An error occurred binding {Property}", "IsVisible");
        }

        Assert.Equal(6, inner.Logged.Count);
        Assert.Empty(capture.Events);
        Assert.True(sink.IsEnabled(LogEventLevel.Error, "Visual"));
        Assert.False(sink.IsEnabled(LogEventLevel.Debug, "Visual"));
    }
}
