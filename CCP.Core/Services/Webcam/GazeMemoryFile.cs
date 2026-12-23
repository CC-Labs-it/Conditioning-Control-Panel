using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Serilog;

namespace ConditioningControlPanel.Services.Webcam
{
    /// <summary>
    /// The known looks of one person at one screen and camera, in the profile folder of this computer. Only numbers:
    /// for each look the place, where the head was, and the short rows <see cref="EyePicture.Numbers"/> made of both
    /// eyes. No frame, no picture of a face. On Windows the head locks the file to the user's account
    /// (<see cref="Lock"/>); elsewhere only the user may read it. Never sent anywhere.
    /// </summary>
    public static class GazeMemoryFile
    {
        private const string Prefix = "webcam-gaze-", Suffix = ".bin";
        /// <summary>Every memory in a profile folder, a half-written one included.</summary>
        internal const string Pattern = Prefix + "*" + Suffix + "*";
        private const int Version = 1;
        private const float Step = .002f;     // the rows have length one, so a number is rarely beyond a tenth
        private static readonly object Gate = new();

        /// <summary>Set by the head: encrypts and decrypts for this user account. Null keeps the bytes as they are.</summary>
        public static Func<byte[], byte[]>? Lock { get; set; }
        public static Func<byte[], byte[]>? Unlock { get; set; }

        internal static string PathOf(string key) => Path.Combine(CorePaths.UserData,
            Prefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..12].ToLowerInvariant() + Suffix);

        internal static List<GazeLook> Load(string key)
        {
            var looks = new List<GazeLook>();
            try
            {
                byte[] bytes;
                lock (Gate)
                {
                    var path = PathOf(key);
                    if (!File.Exists(path)) return looks;
                    bytes = File.ReadAllBytes(path);
                }
                if (Unlock != null) bytes = Unlock(bytes);
                using var r = new BinaryReader(new MemoryStream(bytes));
                if (r.ReadInt32() != Version || r.ReadInt32() != GazeLook.Row) return looks;   // made by another version: learned again
                int count = r.ReadInt32();
                for (int i = 0; i < count; i++)
                {
                    var when = new DateTime(r.ReadInt64(), DateTimeKind.Utc);
                    var seen = new GazeLook.Frame[r.ReadByte()];
                    for (int k = 0; k < seen.Length; k++)
                    {
                        double[] turn = Read(r, 9), eyes = Read(r, 3), at = Read(r, 2);
                        var numbers = new float[GazeLook.Row * r.ReadByte()];
                        for (int j = 0; j < numbers.Length; j++) numbers[j] = r.ReadSByte() * Step;
                        seen[k] = new GazeLook.Frame(turn, eyes, at[0], at[1], numbers);
                    }
                    if (seen.Length > 0) looks.Add(new GazeLook { Seen = seen, When = when });
                }
                return looks;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[Webcam] what was remembered about the eyes could not be read; it is learned again");
                return new List<GazeLook>();
            }
        }

        /// <summary>Written beside the old file and then swapped, so a crash never leaves half of it.</summary>
        internal static bool Save(string key, IReadOnlyList<GazeLook> looks)
        {
            string path = PathOf(key), tmp = path + ".tmp";
            try
            {
                using var m = new MemoryStream();
                using (var w = new BinaryWriter(m, Encoding.UTF8, leaveOpen: true))
                {
                    w.Write(Version); w.Write(GazeLook.Row); w.Write(looks.Count);
                    foreach (var look in looks)
                    {
                        w.Write(look.When.Ticks); w.Write((byte)look.Seen.Length);
                        foreach (var f in look.Seen)
                        {
                            foreach (var v in f.Turn) w.Write((float)v);
                            foreach (var v in f.Eyes) w.Write((float)v);
                            w.Write((float)f.X); w.Write((float)f.Y);
                            w.Write((byte)(f.Numbers.Length / GazeLook.Row));
                            foreach (var v in f.Numbers) w.Write((sbyte)Math.Clamp(MathF.Round(v / Step), -127, 127));
                        }
                    }
                }
                var bytes = m.ToArray();
                if (Lock != null) bytes = Lock(bytes);
                lock (Gate)
                {
                    Directory.CreateDirectory(CorePaths.UserData);
                    var open = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
                    if (!OperatingSystem.IsWindows()) open.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                    using (var file = new FileStream(tmp, open)) file.Write(bytes);
                    File.Move(tmp, path, overwrite: true);
                }
                return true;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[Webcam] what was learned about the eyes could not be saved");
                try { File.Delete(tmp); } catch (Exception cleanup) { Log.Debug("tmp cleanup: {E}", cleanup.Message); }
                return false;
            }
        }

        /// <summary>Every memory, for every screen and camera.</summary>
        public static void DeleteAll()
        {
            lock (Gate)
            {
                if (!Directory.Exists(CorePaths.UserData)) return;
                foreach (var file in Directory.GetFiles(CorePaths.UserData, Pattern))
                    try { File.Delete(file); }
                    catch (Exception ex) { Log.Warning(ex, "[Webcam] what was remembered about the eyes could not be deleted"); }
            }
        }

        private static double[] Read(BinaryReader r, int n)
        {
            var o = new double[n];
            for (int i = 0; i < n; i++) o[i] = r.ReadSingle();
            return o;
        }
    }
}
