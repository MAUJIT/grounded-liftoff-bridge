using System;

namespace BridgeProbe
{
    /// <summary>Pure math (no Unity types) so it can be unit-tested. Unity axes: X right, Y up, Z forward.
    /// Unreal axes: X forward, Y right, Z up. UE = (Unity.Z, Unity.X, Unity.Y), a cyclic permutation (no mirroring).</summary>
    public static class PoseMath
    {
        public static void ToUe(float ux, float uy, float uz, out float x, out float y, out float z)
        {
            x = uz; y = ux; z = uy;
        }

        /// <summary>Rotate a vector by a Unity quaternion (x,y,z,w).</summary>
        public static void Rotate(float qx, float qy, float qz, float qw, float vx, float vy, float vz,
            out float rx, out float ry, out float rz)
        {
            // t = 2 * cross(q.xyz, v); v' = v + w*t + cross(q.xyz, t)
            float tx = 2f * (qy * vz - qz * vy);
            float ty = 2f * (qz * vx - qx * vz);
            float tz = 2f * (qx * vy - qy * vx);
            rx = vx + qw * tx + (qy * tz - qz * ty);
            ry = vy + qw * ty + (qz * tx - qx * tz);
            rz = vz + qw * tz + (qx * ty - qy * tx);
        }

        /// <summary>FRotator (pitch, yaw, roll degrees) from a Unity rotation quaternion.</summary>
        public static void UeRotator(float qx, float qy, float qz, float qw, out float pitch, out float yaw, out float roll)
        {
            Rotate(qx, qy, qz, qw, 0, 0, 1, out var fx, out var fy, out var fz); // Unity forward
            Rotate(qx, qy, qz, qw, 0, 1, 0, out var ux, out var uy, out var uz); // Unity up
            ToUe(fx, fy, fz, out var f0, out var f1, out var f2);
            ToUe(ux, uy, uz, out var u0, out var u1, out var u2);
            FromVectors(f0, f1, f2, u0, u1, u2, out pitch, out yaw, out roll);
        }

        /// <summary>FRotator from UE-axis forward and up vectors.</summary>
        public static void FromVectors(float fx, float fy, float fz, float ux, float uy, float uz,
            out float pitch, out float yaw, out float roll)
        {
            double p = Math.Asin(Math.Max(-1.0, Math.Min(1.0, fz)));
            double y = Math.Atan2(fy, fx);
            double sp = Math.Sin(p), cp = Math.Cos(p), sy = Math.Sin(y), cy = Math.Cos(y);
            double r0x = -sy, r0y = cy;                       // right0
            double u0x = -sp * cy, u0y = -sp * sy, u0z = cp;  // up0
            double r = Math.Atan2(ux * r0x + uy * r0y, ux * u0x + uy * u0y + uz * u0z);
            const double d = 180.0 / Math.PI;
            pitch = (float)(p * d); yaw = (float)(y * d); roll = (float)(r * d);
        }
    }
}
