using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WebKitGTK plays the sound of a clip whose video it cannot decode: "playing" fires, the time moves and videoWidth
/// stays 0. The real page script runs in node on a fake video element and a stepped clock.</summary>
public sealed class BrowserVideoPictureTests
{
    // run(s): the clip plays s seconds, one watchdog tick per second. idle(s): the clock alone moves.
    private const string Dom = """
        let clock=0; const ticks=[], sent=[];
        const element=()=>({style:{},dataset:{},classList:{toggle(){},add(){}},append(){},replaceChildren(){},remove(){}});
        const v=Object.assign(element(),{paused:true,ended:false,currentTime:0,duration:60,videoWidth:0,videoHeight:0,readyState:4,
          played:{length:1,start:()=>0,end:()=>v.currentTime},
          play(){v.paused=false; v.ended=false; return Promise.resolve();},pause(){v.paused=true;},load(){},removeAttribute(){}});
        Object.defineProperty(globalThis,'performance',{value:{now:()=>clock}});
        globalThis.setInterval=f=>ticks.push(f); globalThis.clearInterval=()=>{};
        globalThis.document={body:element(),createElement:t=>t==='video'?v:element()};
        globalThis.window={addEventListener(){},invokeCSharpAction:s=>{const m=JSON.parse(s); if(['playing','ended','error'].includes(m.type)) sent.push(m.type+(m.code??''));}};
        const size=w=>{v.videoWidth=w; v.videoHeight=w; v.onresize?.();};
        const idle=s=>{for(let i=0;i<s;i++){clock+=1000; ticks.forEach(f=>f());}};
        const run=s=>{for(let i=0;i<s;i++){if(!v.paused) v.currentTime+=1; idle(1);}};
        const finish=()=>{v.ended=true; v.onended();};

        """;

    [Theory]
    // No picture: the host never hears "playing", so it replays the whole clip in LibVLC.
    [InlineData("v.onplaying(); run(3);", "error101")]
    [InlineData("v.onplaying(); v.currentTime=0.3; finish();", "error101")]
    [InlineData("v.onplaying(); ccpVideo.pause(); idle(60); ccpVideo.resume(); v.onplaying(); run(3);", "error101")]
    // A picture, with no frame callback at all (hidden or covered window, or an engine without them).
    [InlineData("size(1920); v.onplaying(); run(30); finish();", "playing,ended")]
    [InlineData("size(1920); v.onplaying(); finish();", "playing,ended")]
    // The size arrives late, a slow start, and a host pause before the size is known.
    [InlineData("v.onplaying(); size(1920); run(5);", "playing")]
    [InlineData("idle(8); size(3840); v.onplaying(); run(3);", "playing")]
    [InlineData("v.onplaying(); idle(8);", "")]
    [InlineData("v.onplaying(); ccpVideo.pause(); idle(60);", "")]
    // Loop passes keep the picture; a fill clip without one ends the run, as every fill error does.
    [InlineData("size(1920); v.onplaying(); run(5); finish(); v.currentTime=0; v.onplaying(); run(3);", "playing,playing", 60000)]
    [InlineData("size(1920); v.onplaying(); run(5); finish(); size(0); v.currentTime=0; run(3);", "playing,ended", 60000, true)]
    [InlineData("size(1920); v.onplaying(); run(5); finish(); size(0); v.currentTime=0; idle(2); size(640); v.onplaying(); run(3);", "playing,playing", 60000, true)]
    // While the fill clip loads, an engine may still report the played ranges of the clip before it.
    [InlineData("size(1920); v.onplaying(); run(5); finish(); size(0); v.readyState=0; idle(2); v.readyState=4; v.currentTime=0; size(640); v.onplaying(); run(3);", "playing,playing", 60000, true)]
    public void AClipWithoutAPictureFailsAndAClipWithOnePlays(string drive, string expected, long loopUntilMs = 0, bool fill = false)
    {
        var script = BrowserVideoSurface.BuildScript("http://localhost/clip", 0.5, "s", true, loopUntilMs: loopUntilMs,
            fillUrls: fill ? new[] { "http://localhost/fill" } : null);
        Assert.Equal(expected, Node(Dom + script + "\nconst ccpVideo=window.ccpVideo;\n" + drive + "\nprocess.stdout.write(sent.join(','));"));
    }

    private static string Node(string js)
    {
        var utf8 = new UTF8Encoding(false);
        var psi = new ProcessStartInfo("node") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, StandardInputEncoding = utf8, StandardOutputEncoding = utf8, StandardErrorEncoding = utf8 };
        Process p;
        try { p = Process.Start(psi)!; }
        catch (Win32Exception) { Assert.Skip("node is not on PATH: the page script check needs it"); throw; }
        using (p)
        {
            p.StandardInput.Write(js); p.StandardInput.Close();
            var err = p.StandardError.ReadToEndAsync(); var output = p.StandardOutput.ReadToEnd();
            Assert.True(p.WaitForExit(30_000), "node timed out");
            Assert.True(p.ExitCode == 0, err.Result);
            return output;
        }
    }
}
