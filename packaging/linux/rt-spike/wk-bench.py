#!/usr/bin/env python3
"""rt-linux-spike/wk-bench.py - one URL in a WebKitGTK web view, the engine Avalonia.Controls.WebView 12.1 drives on
Linux (webkit2gtk-4.1, GTK3, engine default settings like the app). Quits when the page title says SPIKE-DONE.

  python3 wk-bench.py URL [--size 1920x1080] [--info out.json] [--scrolller-block] [--timeout 600]

--scrolller-block compiles and adds the same content-blocker rule the app puts on every WebKitGTK view
(CCP.Avalonia/Platform/ScrolllerWebKitFilter.cs) BEFORE the first load, as WebHost does. Engine facts go to --info.
"""
import argparse
import ctypes
import json
import os
import sys

NVIDIA_PROBES = ('/proc/driver/nvidia/version', '/sys/module/nvidia')
GST_LOW_PRIORITY_HW_DECODERS = (
    'nvh264dec:1,nvh265dec:1,nvav1dec:1,nvvp9dec:1,nvvp8dec:1,nvh264sldec:1,nvh265sldec:1,nvav1sldec:1,'
    'nvmpeg2videodec:1,nvmpeg4videodec:1,nvmpegvideodec:1,nvjpegdec:1,'
    'vah264dec:1,vah265dec:1,vaav1dec:1,vavp9dec:1,vavp8dec:1,vajpegdec:1,vampeg2dec:1,vavp9alphadecodebin:1,'
    'vaapidecodebin:1,vaapih264dec:1,vaapih265dec:1,vaapivp9dec:1,vaapivp8dec:1,vaapiav1dec:1,vaapimpeg2dec:1,vaapijpegdec:1,'
    'v4l2slh264dec:1,v4l2slh265dec:1,v4l2slvp9dec:1,v4l2slav1dec:1,'
    'v4l2h264dec:1,v4l2h265dec:1,v4l2vp8dec:1,v4l2vp9dec:1'
)


def choose_high_rate_throttle_fps(refresh_hz, min_target_fps=61):
    """Smallest integer divisor of refresh_hz strictly < refresh_hz and >= min_target_fps, or None."""
    if not refresh_hz or refresh_hz <= 60:
        return None
    for fps in range(max(61, min_target_fps), refresh_hz):
        if refresh_hz % fps == 0:
            return fps
    return None


def probe_drm_refresh_hz(drm_dir='/dev/dri'):
    """Probe active DRM CRTC refresh rates via libdrm.so.2 and return the maximum Hz, or None."""
    if not sys.platform.startswith('linux') or not os.path.isdir(drm_dir):
        return None
    try:
        lib = ctypes.CDLL('libdrm.so.2')
    except OSError:
        return None

    class Mode(ctypes.Structure):
        _fields_ = [
            ('clock', ctypes.c_uint32), ('hdisplay', ctypes.c_uint16), ('hsync_start', ctypes.c_uint16),
            ('hsync_end', ctypes.c_uint16), ('htotal', ctypes.c_uint16), ('hskew', ctypes.c_uint16),
            ('vdisplay', ctypes.c_uint16), ('vsync_start', ctypes.c_uint16), ('vsync_end', ctypes.c_uint16),
            ('vtotal', ctypes.c_uint16), ('vscan', ctypes.c_uint16), ('vrefresh', ctypes.c_uint32),
            ('flags', ctypes.c_uint32), ('type', ctypes.c_uint32), ('name', ctypes.c_char * 32),
        ]

    class Crtc(ctypes.Structure):
        _fields_ = [
            ('crtc_id', ctypes.c_uint32), ('buffer_id', ctypes.c_uint32),
            ('x', ctypes.c_uint32), ('y', ctypes.c_uint32), ('width', ctypes.c_uint32), ('height', ctypes.c_uint32),
            ('mode_valid', ctypes.c_int), ('mode', Mode), ('gamma_size', ctypes.c_int),
        ]

    class Res(ctypes.Structure):
        _fields_ = [
            ('count_fbs', ctypes.c_int), ('fbs', ctypes.c_void_p),
            ('count_crtcs', ctypes.c_int), ('crtcs', ctypes.POINTER(ctypes.c_uint32)),
            ('count_connectors', ctypes.c_int), ('connectors', ctypes.c_void_p),
            ('count_encoders', ctypes.c_int), ('encoders', ctypes.c_void_p),
            ('min_width', ctypes.c_uint32), ('max_width', ctypes.c_uint32),
            ('min_height', ctypes.c_uint32), ('max_height', ctypes.c_uint32),
        ]

    try:
        lib.drmModeGetResources.restype = ctypes.POINTER(Res)
        lib.drmModeGetCrtc.restype = ctypes.POINTER(Crtc)
        max_hz = 0
        for card in range(8):
            path = os.path.join(drm_dir, f'card{card}')
            if not os.path.exists(path):
                continue
            try:
                fd = os.open(path, os.O_RDONLY)
            except OSError:
                continue
            try:
                res = lib.drmModeGetResources(fd)
                if not res:
                    continue
                try:
                    for i in range(res.contents.count_crtcs):
                        crtc = lib.drmModeGetCrtc(fd, res.contents.crtcs[i])
                        if not crtc:
                            continue
                        try:
                            if not crtc.contents.mode_valid:
                                continue
                            m = crtc.contents.mode
                            hz = int(m.vrefresh) if m.vrefresh > 0 else (
                                round(m.clock * 1000.0 / (m.htotal * m.vtotal))
                                if m.htotal > 0 and m.vtotal > 0 and m.clock > 0 else 0
                            )
                            if hz > max_hz:
                                max_hz = hz
                        finally:
                            lib.drmModeFreeCrtc(crtc)
                finally:
                    lib.drmModeFreeResources(res)
            finally:
                os.close(fd)
        return max_hz if max_hz > 0 else None
    except Exception:
        return None


def resolve_throttle_fps(env, mon_refresh_mhz=0, gdk_backend=None, drm_hz=None):
    """Determine WEBKIT_DISPLAY_REFRESH_THROTTLE_FPS value (or None to leave unset)."""
    shm_active = env.get('WEBKIT_DMABUF_RENDERER_FORCE_SHM') == '1' and env.get('WEBKIT_DISABLE_DMABUF_RENDERER') != '1'
    backend = gdk_backend if gdk_backend is not None else env.get('GDK_BACKEND')

    if 'SPIKE_THROTTLE_FPS' in env:
        req = env['SPIKE_THROTTLE_FPS'].strip().lower()
        if req in ('', '0', 'off', 'none', 'false'):
            return None
        if req in ('auto', 'high'):
            hz = round(mon_refresh_mhz / 1000.0) if mon_refresh_mhz and mon_refresh_mhz > 0 else (
                0 if backend == 'x11' else (drm_hz or 0)
            )
            fps = choose_high_rate_throttle_fps(hz, 61)
            return str(fps) if fps else None
        return req

    if 'WEBKIT_DISPLAY_REFRESH_THROTTLE_FPS' in env:
        return env['WEBKIT_DISPLAY_REFRESH_THROTTLE_FPS']

    if backend == 'x11' or not shm_active:
        return None

    hz = round(mon_refresh_mhz / 1000.0) if mon_refresh_mhz and mon_refresh_mhz > 0 else (drm_hz or 0)
    fps = choose_high_rate_throttle_fps(hz, 61)
    return str(fps) if fps else None


def apply_webkit_env(env=os.environ, exists=os.path.exists, mon_refresh_mhz=None, drm_hz=None):
    """Apply LinuxWebKitEnv GStreamer + NVIDIA SHM stability fixes unless explicitly overridden."""
    env.setdefault('NO_AT_BRIDGE', '1')
    env.setdefault('PULSE_PROP', 'state.restore-props=false')
    env.setdefault('GST_PLUGIN_FEATURE_RANK', GST_LOW_PRIORITY_HW_DECODERS)
    env.setdefault('WEBKIT_GST_ALLOW_PLAYBACK_OF_INVISIBLE_VIDEOS', '1')
    env.setdefault('WEBKIT_GST_USE_PLAYBIN3', '1')

    nvidia = any(exists(p) for p in NVIDIA_PROBES)
    if 'WEBKIT_DISABLE_DMABUF_RENDERER' not in env and 'WEBKIT_DMABUF_RENDERER_FORCE_SHM' not in env and nvidia:
        env['WEBKIT_DMABUF_RENDERER_FORCE_SHM'] = '1'

    if 'WEBKIT_GST_DISABLE_GL_SINK' not in env and (
        nvidia or env.get('LIBGL_ALWAYS_SOFTWARE') == '1' or env.get('WEBKIT_DISABLE_DMABUF_RENDERER') == '1'
    ):
        env['WEBKIT_GST_DISABLE_GL_SINK'] = '1'

    # Apply throttle only when monitor refresh rate is known or explicitly requested via SPIKE_THROTTLE_FPS
    if mon_refresh_mhz is not None or drm_hz is not None or 'SPIKE_THROTTLE_FPS' in env:
        val = resolve_throttle_fps(env, mon_refresh_mhz=mon_refresh_mhz or 0, drm_hz=drm_hz)
        if val is None:
            env.pop('WEBKIT_DISPLAY_REFRESH_THROTTLE_FPS', None)
        else:
            env['WEBKIT_DISPLAY_REFRESH_THROTTLE_FPS'] = val


def pick_horizontal_monitor_rect(monitors):
    """Pick horizontal monitor: prefer primary if horizontal, else top-right horizontal (y asc, -(x+width))."""
    items = [m for m in (monitors or ()) if m and m.get('width', 0) > 0 and m.get('height', 0) > 0]
    if not items:
        return None
    horiz = [m for m in items if m['width'] >= m['height']]
    for m in horiz:
        if m.get('primary'):
            return m
    if horiz:
        horiz.sort(key=lambda m: (m['y'], -(m['x'] + m['width'])))
        return horiz[0]
    for m in items:
        if m.get('primary'):
            return m
    return items[0]


def pick_horizontal_monitor(disp):
    """Select the target Gdk.Monitor: prefer horizontal primary, else top-right horizontal."""
    if not disp:
        return None, None
    n = disp.get_n_monitors()
    rects = []
    mons = {}
    for i in range(n):
        m = disp.get_monitor(i)
        if not m:
            continue
        wa = m.get_workarea()
        geo = m.get_geometry()
        # Use workarea for placement and geometry aspect for orientation
        is_prim = bool(m.is_primary())
        rects.append({
            'index': i,
            'x': wa.x,
            'y': wa.y,
            'width': wa.width,
            'height': wa.height,
            'geoWidth': geo.width,
            'geoHeight': geo.height,
            'primary': is_prim,
        })
        mons[i] = m
    # Filter horizontal using physical/logical geometry when available
    horiz_rects = [r for r in rects if r['geoWidth'] >= r['geoHeight']]
    chosen = pick_horizontal_monitor_rect(horiz_rects if horiz_rects else rects)
    if not chosen:
        return None, None
    return mons[chosen['index']], chosen


def center_window(win, w, h, Gtk, Gdk):
    """Center the window on the chosen horizontal monitor's workarea."""
    disp = Gdk.Display.get_default()
    mon, rect = pick_horizontal_monitor(disp)
    if not mon or not rect:
        win.set_position(Gtk.WindowPosition.CENTER)
        return None
    x = rect['x'] + max(0, (rect['width'] - w) // 2)
    y = rect['y'] + max(0, (rect['height'] - h) // 2)
    win.move(x, y)
    return {
        'x': x,
        'y': y,
        'width': w,
        'height': h,
        'monitorIndex': rect['index'],
        'primary': rect['primary'],
        'refreshMhz': mon.get_refresh_rate(),
        'workarea': {'x': rect['x'], 'y': rect['y'], 'width': rect['width'], 'height': rect['height']},
    }


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('url')
    ap.add_argument('--size', default='1920x1080')
    ap.add_argument('--info')
    ap.add_argument('--scrolller-block', action='store_true')
    ap.add_argument('--timeout', type=int, default=600)
    a = ap.parse_args()

    apply_webkit_env()

    import gi  # noqa: E402
    gi.require_version('Gtk', '3.0')
    gi.require_version('Gdk', '3.0')
    api = None
    for v in ('4.1', '4.0'):
        try:
            gi.require_version('WebKit2', v)
            api = v
            break
        except ValueError:
            pass
    if not api:
        print('wk-bench: no WebKit2 GObject typelib. Install one of: gir1.2-webkit2-4.1 (Debian/Ubuntu), '
              'webkit2gtk4.1 (Fedora), webkit2gtk-4.1 (Arch)', file=sys.stderr)
        sys.exit(3)
    from gi.repository import Gdk, GLib, Gtk, WebKit2  # noqa: E402

    disp = Gdk.Display.get_default()
    mon, _ = pick_horizontal_monitor(disp)
    mon_mhz = mon.get_refresh_rate() if mon else 0
    throttle_val = resolve_throttle_fps(
        os.environ,
        mon_refresh_mhz=mon_mhz,
        gdk_backend=os.environ.get('GDK_BACKEND'),
        drm_hz=probe_drm_refresh_hz(),
    )
    if throttle_val is None:
        os.environ.pop('WEBKIT_DISPLAY_REFRESH_THROTTLE_FPS', None)
    else:
        os.environ['WEBKIT_DISPLAY_REFRESH_THROTTLE_FPS'] = throttle_val

    RULES = '[{"trigger":{"url-filter":"^[^:]+://+([^:/]+\\\\.)?scrolller\\\\.com[/:]"},"action":{"type":"block"}}]'
    info = {
        'api': api,
        'webkit': '%d.%d.%d' % (WebKit2.get_major_version(), WebKit2.get_minor_version(), WebKit2.get_micro_version()),
        'gtk': '%d.%d.%d' % (Gtk.get_major_version(), Gtk.get_minor_version(), Gtk.get_micro_version()),
        'flatpak': os.path.exists('/.flatpak-info'),
        'session': os.environ.get('XDG_SESSION_TYPE'), 'wayland': bool(os.environ.get('WAYLAND_DISPLAY')),
        'gdkBackend': os.environ.get('GDK_BACKEND'),
        'env': {k: v for k, v in os.environ.items()
                if k.startswith('WEBKIT_') or k.startswith('GST_')
                or k in ('LIBGL_ALWAYS_SOFTWARE', 'GSK_RENDERER', 'SPIKE_THROTTLE_FPS')},
        'scrolllerFilter': None, 'webProcessGone': None, 'timedOut': False, 'windowPlacement': None,
    }
    if os.path.exists('/.flatpak-info'):
        try:
            info['flatpakInfo'] = open('/.flatpak-info').read()[:600]
        except OSError:
            pass

    w, h = (int(x) for x in a.size.split('x'))
    win = Gtk.Window(title='Racing Thoughts spike (WebKitGTK)')
    win.set_default_size(w, h)
    placed = center_window(win, w, h, Gtk, Gdk)
    info['windowPlacement'] = placed
    if placed:
        print(
            f"[wk-bench] target monitor {placed['monitorIndex']} workarea="
            f"{placed['workarea']['width']}x{placed['workarea']['height']}+{placed['workarea']['x']}+{placed['workarea']['y']} "
            f"pos={placed['x']},{placed['y']} refreshMhz={placed['refreshMhz']}",
            flush=True,
        )

    view = WebKit2.WebView()
    s = view.get_settings()
    s.set_enable_webgl(True)
    s.set_media_playback_requires_user_gesture(False)
    s.set_enable_write_console_messages_to_stdout(True)
    try:
        info['hardwareAcceleration'] = s.get_hardware_acceleration_policy().value_nick
    except Exception as e:  # removed in some builds
        info['hardwareAcceleration'] = 'n/a: %s' % e
    try:
        view.set_is_muted(True)  # every test browser starts muted (owner rule)
    except Exception:
        pass
    win.add(view)

    def finish(*_):
        if a.info:
            with open(a.info, 'w') as f:
                json.dump(info, f, indent=1)
        Gtk.main_quit()
        return False

    def on_title(v, _p):
        if v.get_title() == 'SPIKE-DONE':
            GLib.timeout_add(500, finish)

    def on_gone(_v, reason):
        info['webProcessGone'] = getattr(reason, 'value_nick', str(reason))
        finish()

    def on_timeout():
        info['timedOut'] = True
        return finish()

    def on_place(*_):
        re_placed = center_window(win, w, h, Gtk, Gdk)
        if re_placed:
            info['windowPlacement'] = re_placed
        return False

    win.connect('realize', on_place)
    win.connect('map-event', on_place)
    view.connect('notify::title', on_title)
    view.connect('web-process-terminated', on_gone)
    win.connect('destroy', finish)
    GLib.timeout_add_seconds(a.timeout, on_timeout)

    def go():
        view.load_uri(a.url)
        return False

    if a.scrolller_block:
        out_dir = os.path.dirname(os.path.abspath(a.info or '.')) or '.'
        store = WebKit2.UserContentFilterStore.new(os.path.join(out_dir, 'webkit-filters'))

        def saved(st, res):
            try:
                flt = st.save_finish(res)
                view.get_user_content_manager().add_filter(flt)
                info['scrolllerFilter'] = 'compiled and added'
            except Exception as e:
                info['scrolllerFilter'] = 'FAILED: %s' % e
            go()

        store.save('ccp-scrolller-block-spike', GLib.Bytes.new(RULES.encode()), None, saved)
    else:
        GLib.idle_add(go)

    win.show_all()
    win.present()
    Gtk.main()


if __name__ == '__main__':
    main()
