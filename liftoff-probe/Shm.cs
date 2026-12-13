using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;

namespace BridgeProbe
{
    /// <summary>Writer side of docs/protocol.md (v1). File-backed so a Lua reader can use plain io.open.</summary>
    public sealed class Shm : IDisposable
    {
        public const int Size = 256;
        public const uint Magic = 0x47445242;
        public static readonly string Dir = Path.Combine(System.Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? Path.GetTempPath(), "grounded-liftoff-bridge");
        public static readonly string StatePath = Path.Combine(Dir, "state.bin");
        public static readonly string FlagPath = Path.Combine(Dir, "active.flag");

        readonly MemoryMappedFile mmf;
        readonly MemoryMappedViewAccessor v;
        uint seq;

        public Shm()
        {
            Directory.CreateDirectory(Dir);
            var fs = new FileStream(StatePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
            mmf = MemoryMappedFile.CreateFromFile(fs, null, Size, MemoryMappedFileAccess.ReadWrite, null, HandleInheritability.None, false);
            v = mmf.CreateViewAccessor(0, Size, MemoryMappedFileAccess.ReadWrite);
            v.Write(0, Magic); v.Write(4, 1u);
            seq = 0; v.Write(8, seq); v.Write(252, seq);
        }

        public struct Sample
        {
            public uint Flags; public double Time; public ulong Frame;
            public float CamX, CamY, CamZ, Pitch, Yaw, Roll, FovV;
            public float DX, DY, DZ, VX, VY, VZ, WX, WY, WZ, Mass;
        }

        public void Write(in Sample s)
        {
            seq++; v.Write(8, seq); Thread.MemoryBarrier();           // odd: writing
            v.Write(12, s.Flags); v.Write(16, s.Time); v.Write(24, s.Frame);
            v.Write(32, s.CamX); v.Write(36, s.CamY); v.Write(40, s.CamZ);
            v.Write(44, s.Pitch); v.Write(48, s.Yaw); v.Write(52, s.Roll); v.Write(56, s.FovV);
            v.Write(64, s.DX); v.Write(68, s.DY); v.Write(72, s.DZ);
            v.Write(76, s.VX); v.Write(80, s.VY); v.Write(84, s.VZ);
            v.Write(88, s.WX); v.Write(92, s.WY); v.Write(96, s.WZ); v.Write(100, s.Mass);
            Thread.MemoryBarrier();
            seq++; v.Write(252, seq); Thread.MemoryBarrier(); v.Write(8, seq); // even: done
        }

        /// <summary>True if the Grounded mod touched the flag file in the last 3 s.</summary>
        public static bool BridgeActive()
        {
            try { var fi = new FileInfo(FlagPath); return fi.Exists && (DateTime.UtcNow - fi.LastWriteTimeUtc).TotalSeconds < 3.0; }
            catch { return false; }
        }

        public void Dispose() { v.Dispose(); mmf.Dispose(); }
    }
}
