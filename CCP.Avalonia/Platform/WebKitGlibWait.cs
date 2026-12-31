using System;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Serilog;

namespace System.Runtime.CompilerServices
{
    /// <summary>Not in the framework's public surface; the runtime looks for it by this full name.</summary>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    internal sealed class IgnoresAccessChecksToAttribute(string assemblyName) : Attribute
    {
        public string AssemblyName { get; } = assemblyName;
    }
}

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>
    /// Breaks a deadlock in Avalonia.Controls.WebView's WebKitGTK adapter (upstream issue 117, open in 12.1.2). All web
    /// views share one GLib thread. The UI thread waits for it when a view is created, and it waits for the UI thread when
    /// any other view starts a navigation or loads a resource, so a view created while another page loads froze the app for
    /// good (seen 2026-12-15 at launch: the Home browser loading, the look bake's page being created).
    /// <para>The adapter sends those waits through its own WebViewDispatcher. This puts a subclass in its place whose wait
    /// runs the GLib main loop once the UI thread has not answered for <see cref="Patience"/>: the UI thread's request is
    /// served from there, it comes back, and it answers. An answer inside that time, the usual case, waits as before.</para>
    /// <para>The class is internal to the package, so the subclass is emitted at run time; a package without it, or with
    /// another shape, leaves the old wait in place and says so in the log.</para>
    /// </summary>
    internal static class WebKitGlibWait
    {
        /// <summary>How long the GLib thread only waits, before it runs its loop too.</summary>
        internal static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(250);

        /// <summary>Waits nested deeper than this only wait: a page with hundreds of loads must not grow the stack.</summary>
        internal const int DeepestPump = 24;

        private static readonly TimeSpan Slice = TimeSpan.FromMilliseconds(4);
        private static readonly object Gate = new();
        private static bool _tried;
        [ThreadStatic] private static int _depth;

        /// <summary>Puts the pumping wait in place, once, before the first web view. Linux only; never throws.</summary>
        internal static void Install()
        {
            if (!OperatingSystem.IsLinux()) return;
            lock (Gate)
            {
                if (_tried) return;
                _tried = true;
                try
                {
                    var type = typeof(NativeWebView).Assembly.GetType("Avalonia.Controls.WebViewDispatcher", true)!;
                    var current = type.GetProperty("Current", BindingFlags.Public | BindingFlags.Static)
                        ?? throw new MissingMemberException(type.FullName, "Current");
                    current.SetValue(null, Build(type));
                    Log.Debug("WebKitGlibWait: installed");
                }
                catch (Exception ex) { Log.Warning("WebKitGlibWait: not installed, web views keep the package's own wait ({E})", ex.Message); }
            }
        }

        /// <summary>An instance of a subclass of <paramref name="dispatcher"/> whose InvokeHandler is
        /// <see cref="Invoke"/> and whose InvokeAsyncHandler is <see cref="InvokeAsync"/>.</summary>
        internal static object Build(Type dispatcher)
        {
            var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("CCP.WebKitGlibWait"), AssemblyBuilderAccess.Run);
            // Both classes are internal: the runtime honours this attribute by name on the emitted assembly.
            var pass = typeof(IgnoresAccessChecksToAttribute).GetConstructor([typeof(string)])!;
            foreach (var name in new[] { dispatcher.Assembly.GetName().Name!, typeof(WebKitGlibWait).Assembly.GetName().Name! })
                assembly.SetCustomAttribute(new CustomAttributeBuilder(pass, [name]));
            var made = assembly.DefineDynamicModule("m").DefineType("PumpingWebViewDispatcher", TypeAttributes.Public | TypeAttributes.Sealed, dispatcher);
            Override("InvokeHandler", nameof(Invoke));
            Override("InvokeAsyncHandler", nameof(InvokeAsync));
            return Activator.CreateInstance(made.CreateType())!;

            void Override(string name, string ours)
            {
                var target = dispatcher.GetMethod(name, BindingFlags.Public | BindingFlags.Instance, [typeof(Action)])
                    ?? throw new MissingMethodException(dispatcher.FullName, name);
                var method = made.DefineMethod(name, MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig, target.ReturnType, [typeof(Action)]);
                var il = method.GetILGenerator();
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Call, typeof(WebKitGlibWait).GetMethod(ours, BindingFlags.NonPublic | BindingFlags.Static, [typeof(Action)])!);
                il.Emit(OpCodes.Ret);
                made.DefineMethodOverride(method, target);
            }
        }

        /// <summary>The adapter's wait: runs <paramref name="work"/> on the UI thread and returns once it ran.</summary>
        internal static void Invoke(Action work)
        {
            var ui = Dispatcher.UIThread;
            try
            {
                if (ui.CheckAccess() || !OnGlib()) { ui.Invoke(work); return; }
                Wait(ui.InvokeAsync(work, DispatcherPriority.Send).GetTask(), () => g_main_context_iteration(IntPtr.Zero, 0));
            }
            catch (OperationCanceledException) { }   // only the closing app cancels: a page spoke on the way out
        }

        /// <summary>The adapter's post. The package awaits it in an async void, so a page's message cancelled by the app
        /// closing was an unhandled exception: a clean exit became a crash.</summary>
        internal static Task InvokeAsync(Action work) =>
            UnlessClosing(Dispatcher.UIThread.InvokeAsync(work).GetTask());

        /// <summary><paramref name="post"/>, where a cancellation counts as done: no token goes in, so only the dispatcher
        /// shutting down cancels it.</summary>
        internal static async Task UnlessClosing(Task post)
        {
            try { await post.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }

        /// <summary>Waits for <paramref name="answer"/>, running <paramref name="pump"/> between short waits once
        /// <see cref="Patience"/> is over. What the work threw is thrown here, as Dispatcher.Invoke does.</summary>
        internal static void Wait(Task answer, Action pump)
        {
            var done = (IAsyncResult)answer;
            if (!done.AsyncWaitHandle.WaitOne(Patience) && _depth < DeepestPump)
            {
                _depth++;
                try { while (!done.AsyncWaitHandle.WaitOne(Slice)) pump(); }
                finally { _depth--; }
            }
            answer.GetAwaiter().GetResult();
        }

        private static bool OnGlib()
        {
            var context = g_main_context_default();
            return context != IntPtr.Zero && g_main_context_is_owner(context) != 0;
        }

        [DllImport("libglib-2.0.so.0")] private static extern IntPtr g_main_context_default();
        [DllImport("libglib-2.0.so.0")] private static extern int g_main_context_is_owner(IntPtr context);
        [DllImport("libglib-2.0.so.0")] private static extern int g_main_context_iteration(IntPtr context, int mayBlock);
    }
}
