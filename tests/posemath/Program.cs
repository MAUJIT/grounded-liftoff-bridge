using System;
using BridgeProbe;

static class T
{
    static int fails;
    static void Near(string name, float a, float b, float tol = 0.01f)
    {
        if (Math.Abs(a - b) > tol) { fails++; Console.WriteLine($"FAIL {name}: got {a}, want {b}"); }
        else Console.WriteLine($"ok   {name}");
    }
    // quaternion from axis (unit) and angle degrees, Unity left-handed: positive angle = clockwise looking along the axis
    static (float, float, float, float) Q(float ax, float ay, float az, float deg)
    {
        float h = deg * (float)Math.PI / 360f, s = (float)Math.Sin(h);
        return (ax * s, ay * s, az * s, (float)Math.Cos(h));
    }
    static void Check(string n, (float, float, float, float) q, float ep, float ey, float er)
    {
        PoseMath.UeRotator(q.Item1, q.Item2, q.Item3, q.Item4, out var p, out var y, out var r);
        Near(n + " pitch", p, ep); Near(n + " yaw", y, ey); Near(n + " roll", r, er);
    }
    static int Main()
    {
        Check("identity", Q(0, 1, 0, 0), 0, 0, 0);
        Check("yaw right 90 (unity rotY +90)", Q(0, 1, 0, 90), 0, 90, 0);
        Check("yaw left 45", Q(0, 1, 0, -45), 0, -45, 0);
        Check("pitch up 30 (unity rotX -30)", Q(1, 0, 0, -30), 30, 0, 0);
        Check("pitch down 30 (unity rotX +30)", Q(1, 0, 0, 30), -30, 0, 0);
        Check("bank right 20 (unity rotZ -20)", Q(0, 0, 1, -20), 0, 0, 20);
        Check("bank left 20 (unity rotZ +20)", Q(0, 0, 1, 20), 0, 0, -20);
        // combined: yaw 90, pitch up 30 (unity euler order Z,X,Y: q = qY * qX)
        PoseMath.ToUe(1, 2, 3, out var a, out var b, out var c);
        Near("axis x", a, 3); Near("axis y", b, 1); Near("axis z", c, 2);
        // shared memory round trip through plain file reads (what the Lua side does)
        using (var shm = new Shm())
        {
            var s = new Shm.Sample { Flags = 3, Time = 12.5, Frame = 77, CamX = 1.5f, CamY = -2f, CamZ = 3f, Pitch = 10, Yaw = 20, Roll = 30, FovV = 117, Mass = 0.61f };
            shm.Write(s); shm.Write(s);
            var buf = new byte[Shm.Size];
            using (var f = new System.IO.FileStream(Shm.StatePath, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite)) f.Read(buf, 0, buf.Length);
            Near("shm magic", BitConverter.ToUInt32(buf, 0) == Shm.Magic ? 1 : 0, 1);
            Near("shm seq even", BitConverter.ToUInt32(buf, 8) % 2, 0);
            Near("shm seq==seq_end", BitConverter.ToUInt32(buf, 8) == BitConverter.ToUInt32(buf, 252) ? 1 : 0, 1);
            Near("shm seq value", BitConverter.ToUInt32(buf, 8), 4);
            Near("shm time", (float)BitConverter.ToDouble(buf, 16), 12.5f);
            Near("shm camY", BitConverter.ToSingle(buf, 36), -2f);
            Near("shm fov", BitConverter.ToSingle(buf, 56), 117f);
            Near("shm mass", BitConverter.ToSingle(buf, 100), 0.61f);
        }
        Console.WriteLine(fails == 0 ? "ALL PASS" : fails + " FAILED");
        return fails == 0 ? 0 : 1;
    }
}
