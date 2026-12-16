// Read-only research probe for Liftoff. Logs facts to BepInEx's log; changes nothing on disk.
// Memory-only changes: Application.runInBackground, Rewired's ignore-when-unfocused flag, and a
// transpiler that makes Liftoff's own Application.isFocused checks read true.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using BepInEx;
using HarmonyLib;
using Mono.Cecil;
using Mono.Cecil.Cil;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace BridgeProbe
{
    [BepInPlugin("local.bridge.probe", "Bridge Probe", "0.1.0")]
    public class Probe : BaseUnityPlugin
    {
        const bool PatchFocus = true;
        float nextTick;
        bool droneCensusDone, joyLogged;
        object lastDrone;
        Rigidbody rb;
        Harmony harmony;
        Shm shm;
        Camera flightCam;
        float nextFlag;
        bool prevIgnore; bool rewiredChanged, keysBlocked;
        int tickN;
        bool blankDone;
        readonly List<Collider> disabledColliders = new List<Collider>();
        GameObject ground;

        // Blank world (experimental, memory only): switch off every collider in the scene except the drone's, so Liftoff's map
        // and its kill volumes no longer matter, and lay one big ground plane that behaves like dirt.
        void EnterBlank()
        {
            float groundY = rb.position.y - 0.05f;
            if (Physics.Raycast(rb.position + Vector3.up * 0.5f, Vector3.down, out var hit, 5f, ~0, QueryTriggerInteraction.Ignore)) groundY = hit.point.y;
            int droneLayer = LayerMask.NameToLayer("Drone");
            var drone = rb.transform.root;
            int n = 0;
            foreach (var c in UnityEngine.Object.FindObjectsOfType<Collider>())
            {
                if (!c || !c.enabled) continue;
                if (c.gameObject.layer == droneLayer || c.transform.IsChildOf(drone)) continue;
                c.enabled = false; disabledColliders.Add(c); n++;
            }
            DroneCollisionMaterial mat = null; netUp = true; floorY = groundY - 1f;
            foreach (var m in Resources.FindObjectsOfTypeAll<DroneCollisionMaterial>()) if (m.name == "TerrainDirtBrown01") { mat = m; break; }
            ground = new GameObject("BridgeGround");
            ground.transform.position = new Vector3(rb.position.x, groundY - 1f, rb.position.z);
            var box = ground.AddComponent<BoxCollider>(); box.size = new Vector3(8000f, 2f, 8000f);
            var oc = ground.AddComponent<DroneObjectCollider>(); oc.collisionMaterial = mat;
            box.material = GroundSurface;
            tileMat = mat;
            wallY = groundY; wallMat = mat;
            BuildWall(new Vector3(rb.position.x, groundY, rb.position.z), 60f, 48, mat);
            Logger.LogInfo($"blank world: disabled {n} colliders, ground plane at y={groundY:F2} material={(mat ? mat.name : "none")}");
        }

        // ---- terrain tiles: Grounded's ground, sampled by the Lua mod, rebuilt here as mesh colliders ----
        const int TS = 8;                       // cells per tile side
        static readonly string TerrPath = System.IO.Path.Combine(Shm.Dir, "terrain.bin");
        class Tile { public GameObject go; public Mesh mesh; public float[] hs; public int ti, tj; }
        readonly Dictionary<long, Tile> tiles = new Dictionary<long, Tile>();
        DroneCollisionMaterial tileMat; float floorY; uint lastTerrSeq; float nextTerr;
        bool spawnFixed;
        // The flat Liftoff spawn height can sit inside Grounded's real ground. Once tiles exist, lift the drone onto the
        // surface under it (only while it is still at rest), then drop the safety floor.
        void FixSpawn()
        {
            var origin = rb.position + Vector3.up * 30f;
            RaycastHit[] hits = Physics.RaycastAll(origin, Vector3.down, 80f, ~0, QueryTriggerInteraction.Ignore);
            float best = float.NegativeInfinity;
            foreach (var h in hits) if (h.collider && h.collider.name.StartsWith("BridgeTile")) best = Math.Max(best, h.point.y);
            if (float.IsNegativeInfinity(best)) return;   // tile under the drone not live yet, try again
            if (rb.velocity.magnitude < 1.5f && best > rb.position.y - 0.12f)
            {
                var p = rb.position; p.y = best + 0.12f;
                rb.position = p; rb.transform.position = p; rb.velocity = Vector3.zero; rb.angularVelocity = Vector3.zero;
                Logger.LogInfo($"spawn lifted onto terrain: ground y={best:F2}");
            }
            spawnFixed = true;
        }
        Vector3 homePos; Quaternion homeRot; bool homeKnown;
        void SaveHome() { if (rb) { homePos = rb.position; homeRot = rb.rotation; homeKnown = true; } }
        // The Grounded side takes the drone's height at F8 as ground level. Started from a fallen or high drone, the whole
        // yard (ground, ceiling, walls) ends up shifted, so always start from Liftoff's own spawn point.
        void GoHome()
        {
            if (!rb || !homeKnown) return;
            rb.position = homePos; rb.rotation = homeRot; rb.transform.SetPositionAndRotation(homePos, homeRot);
            rb.velocity = Vector3.zero; rb.angularVelocity = Vector3.zero;
            Logger.LogInfo($"drone returned to the spawn point y={homePos.y:F2}");
        }
        bool netUp; float prevDepen;
        float TileUnder(Vector3 at)
        {
            float best = float.NegativeInfinity;
            foreach (var h in Physics.RaycastAll(at + Vector3.up * 200f, Vector3.down, 600f, ~0, QueryTriggerInteraction.Ignore))
                if (h.collider && h.collider.name.StartsWith("BridgeTile")) best = Math.Max(best, h.point.y);
            return best;
        }
        // Never let the drone fall out of the world, and never freeze it: while there is no terrain under it (just reset, or
        // the tiles are not traced yet) a safety floor sits under the drone; once a tile is there the floor moves far away.
        // Right after a spawn or reset, a drone that is inside the ground is also lifted onto it.
        void KeepOnGround()
        {
            if (!rb || !ground || resetting) return;
            float best = TileUnder(rb.position);
            var g = ground.transform.position;
            if (float.IsNegativeInfinity(best))
            {
                if (netUp) return;                                  // already in place, do not let it sink with the drone
                netUp = true; g.y = Math.Min(floorY, rb.position.y - 1.2f); ground.transform.position = g;
                Logger.LogInfo($"no terrain under the drone, safety floor at y={g.y + 1f:F2} (drone y={rb.position.y:F2})");
                return;
            }
            if (netUp) { netUp = false; g.y = floorY - 300f; ground.transform.position = g; }
            if (Time.unscaledTime >= guardUntil) return;
            if (best > rb.position.y - 0.02f)
            {
                var p = rb.position; p.y = best + 0.12f;
                rb.position = p; rb.transform.position = p; rb.velocity = Vector3.zero; rb.angularVelocity = Vector3.zero;
                Logger.LogInfo($"spawn guard: ground y={best:F2}, drone lifted to y={p.y:F2}");
            }
            spawnFixed = true; guardUntil = 0f;
        }
        static long TKey(int ti, int tj) => ((long)ti << 32) ^ (uint)tj;
        static int FloorDiv(int a, int b) => (int)Math.Floor((double)a / b);

        void TerrainUpdate()
        {
            if (Time.unscaledTime < nextTerr || !ground) return;
            nextTerr = Time.unscaledTime + 0.2f;
            if (!spawnFixed && tiles.Count >= 4 && rb) FixSpawn();
            byte[] d;
            try
            {
                using (var f = new System.IO.FileStream(TerrPath, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite))
                { d = new byte[f.Length]; int off = 0; while (off < d.Length) { int r = f.Read(d, off, d.Length - off); if (r <= 0) break; off += r; } }
            }
            catch { return; }
            if (d.Length < 28) return;
            if (BitConverter.ToUInt32(d, 0) != 0x314E5254u) return;
            uint seq = BitConverter.ToUInt32(d, 4);
            int i0 = BitConverter.ToInt32(d, 8), j0 = BitConverter.ToInt32(d, 12), n = BitConverter.ToInt32(d, 16);
            float cs = BitConverter.ToSingle(d, 20);
            if (n <= 0 || n > 256 || d.Length != 24 + n * n * 4 + 4) return;
            if (BitConverter.ToUInt32(d, d.Length - 4) != seq || seq == lastTerrSeq) return;
            lastTerrSeq = seq;
            Func<int, int, float> H = (i, j) =>
            {
                int a = i - i0, b = j - j0;
                if (a < 0 || b < 0 || a >= n || b >= n) return -1e9f;
                return BitConverter.ToSingle(d, 24 + (a * n + b) * 4);
            };
            int built = 0;
            int tiMin = FloorDiv(i0, TS), tiMax = FloorDiv(i0 + n - 1, TS), tjMin = FloorDiv(j0, TS), tjMax = FloorDiv(j0 + n - 1, TS);
            var verts = new Vector3[(TS + 1) * (TS + 1)];
            for (int ti = tiMin; ti <= tiMax; ti++)
                for (int tj = tjMin; tj <= tjMax; tj++)
                {
                    int valid = 0; float sum = 0; var hs = new float[(TS + 1) * (TS + 1)];
                    for (int a = 0; a <= TS; a++)
                        for (int b = 0; b <= TS; b++)
                        {
                            float h = H(ti * TS + a, tj * TS + b);
                            hs[a * (TS + 1) + b] = h;
                            if (h > -1e8f) { valid++; sum += h; }
                        }
                    if (valid < 45) continue;           // too many holes: wait for more samples
                    float mean = sum / valid;
                    for (int a = 0; a <= TS; a++)
                        for (int b = 0; b <= TS; b++)
                        {
                            int q = a * (TS + 1) + b;
                            if (hs[q] < -1e8f) hs[q] = mean;
                            verts[q] = new Vector3((tj * TS + b + 0.5f) * cs, hs[q], (ti * TS + a + 0.5f) * cs);
                        }
                    var key = TKey(ti, tj);
                    Tile t;
                    if (tiles.TryGetValue(key, out t))
                    {
                        float maxd = 0; for (int q = 0; q < hs.Length; q++) maxd = Math.Max(maxd, Math.Abs(hs[q] - t.hs[q]));
                        if (maxd < 0.08f) continue;
                    }
                    if (t == null)
                    {
                        t = new Tile { ti = ti, tj = tj };
                        t.go = new GameObject($"BridgeTile_{ti}_{tj}");
                        var mc = t.go.AddComponent<MeshCollider>();
                        var oc = t.go.AddComponent<DroneObjectCollider>(); oc.collisionMaterial = tileMat;
                        mc.material = GroundSurface;
                        tiles[key] = t;
                    }
                    var tris = new int[TS * TS * 6]; int k = 0;
                    for (int a = 0; a < TS; a++)
                        for (int b = 0; b < TS; b++)
                        {
                            int v00 = a * (TS + 1) + b, v10 = (a + 1) * (TS + 1) + b, v01 = a * (TS + 1) + b + 1, v11 = (a + 1) * (TS + 1) + b + 1;
                            tris[k++] = v00; tris[k++] = v10; tris[k++] = v01;
                            tris[k++] = v10; tris[k++] = v11; tris[k++] = v01;
                        }
                    var nm = new Mesh(); nm.vertices = (Vector3[])verts.Clone(); nm.triangles = tris;
                    var col = t.go.GetComponent<MeshCollider>(); col.sharedMesh = nm;   // swap, never leave the collider empty
                    if (t.mesh) UnityEngine.Object.Destroy(t.mesh);
                    t.mesh = nm; t.hs = hs; built++;
                }
            // drop tiles well outside the window
            var drop = new List<long>();
            foreach (var kv in tiles)
                if (kv.Value.ti < tiMin - 1 || kv.Value.ti > tiMax + 1 || kv.Value.tj < tjMin - 1 || kv.Value.tj > tjMax + 1) drop.Add(kv.Key);
            foreach (var k2 in drop) { UnityEngine.Object.Destroy(tiles[k2].go); UnityEngine.Object.Destroy(tiles[k2].mesh); tiles.Remove(k2); }
            if (built > 0 && (tiles.Count < 6 || Time.frameCount % 10 == 0)) Logger.LogInfo($"terrain: built {built} tiles, {tiles.Count} live");
        }

        // ---- creatures: kinematic capsules published by the Grounded mod (bugs.bin) ----
        static readonly string BugsPath = System.IO.Path.Combine(Shm.Dir, "bugs.bin");
        readonly Dictionary<ulong, Rigidbody> bugs = new Dictionary<ulong, Rigidbody>();
        float nextBugs; uint lastBugSeq;
        void BugsUpdate()
        {
            if (Time.unscaledTime < nextBugs) return;
            nextBugs = Time.unscaledTime + 0.05f;
            byte[] d;
            try
            {
                using (var f = new System.IO.FileStream(BugsPath, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite))
                { d = new byte[f.Length]; int off = 0; while (off < d.Length) { int r = f.Read(d, off, d.Length - off); if (r <= 0) break; off += r; } }
            }
            catch { return; }
            if (d.Length < 16 || BitConverter.ToUInt32(d, 0) != 0x31475542u) return;
            uint seq = BitConverter.ToUInt32(d, 4); int n = BitConverter.ToInt32(d, 8);
            if (n < 0 || n > 64 || d.Length < 12 + n * 32 + 4) return;
            if (BitConverter.ToUInt32(d, 12 + n * 32) != seq || seq == lastBugSeq) return;
            lastBugSeq = seq;
            var seen = new HashSet<ulong>();
            for (int i = 0; i < n; i++)
            {
                int o = 12 + i * 32;
                ulong id = BitConverter.ToUInt64(d, o);
                float ex = BitConverter.ToSingle(d, o + 8), ey = BitConverter.ToSingle(d, o + 12), ez = BitConverter.ToSingle(d, o + 16);
                float r = BitConverter.ToSingle(d, o + 20), hh = BitConverter.ToSingle(d, o + 24);
                var pos = new Vector3(ey, ez, ex);   // UE axes -> Unity
                seen.Add(id);
                Rigidbody body;
                if (!bugs.TryGetValue(id, out body) || !body)
                {
                    var go = new GameObject("BridgeBug_" + id);
                    go.transform.position = pos;
                    var cap = go.AddComponent<CapsuleCollider>(); cap.direction = 1;
                    var oc = go.AddComponent<DroneObjectCollider>(); oc.collisionMaterial = tileMat;
                    body = go.AddComponent<Rigidbody>(); body.isKinematic = true; body.useGravity = false;
                    bugs[id] = body;
                }
                var cc = body.GetComponent<CapsuleCollider>();
                cc.radius = Mathf.Max(0.02f, r); cc.height = Mathf.Max(cc.radius * 2f, hh * 2f);
                body.MovePosition(pos);
            }
            var gone = new List<ulong>();
            foreach (var kv in bugs) if (!seen.Contains(kv.Key)) gone.Add(kv.Key);
            foreach (var id in gone) { if (bugs[id]) UnityEngine.Object.Destroy(bugs[id].gameObject); bugs.Remove(id); }
        }
        void ClearBugs() { foreach (var b in bugs.Values) if (b) UnityEngine.Object.Destroy(b.gameObject); bugs.Clear(); lastBugSeq = 0; }



        // ---- OSD capture: Liftoff's HUD camera renders into a transparent texture, written to osd.bin for the launcher's overlay ----
        const int OsdW = 960, OsdH = 540;
        static readonly string OsdPath = System.IO.Path.Combine(Shm.Dir, "osd.bin");
        Camera osdCam; RenderTexture osdRt, osdPrevRt; CameraClearFlags osdClear; Color osdBg; int osdMask;
        System.IO.FileStream osdFs; uint osdSeq; float nextOsd; bool osdBusy;
        void OsdStart(Camera c)
        {
            if (osdCam == c) return;
            OsdStop();
            osdCam = c; osdPrevRt = c.targetTexture; osdClear = c.clearFlags; osdBg = c.backgroundColor;
            osdRt = new RenderTexture(OsdW, OsdH, 16, RenderTextureFormat.ARGB32) { name = "BridgeOsd" };
            c.targetTexture = osdRt; c.clearFlags = CameraClearFlags.SolidColor; c.backgroundColor = new Color(0, 0, 0, 0);
            c.enabled = true;
            try { osdFs = new System.IO.FileStream(OsdPath, System.IO.FileMode.Create, System.IO.FileAccess.ReadWrite, System.IO.FileShare.ReadWrite); } catch (Exception e) { Logger.LogWarning("osd file: " + e.Message); }
            Logger.LogInfo("osd capture started on '" + c.name + "'");
        }
        void OsdStop()
        {
            if (osdCam) { osdCam.targetTexture = osdPrevRt; osdCam.clearFlags = osdClear; osdCam.backgroundColor = osdBg; }
            if (osdRt) { osdRt.Release(); UnityEngine.Object.Destroy(osdRt); }
            osdCam = null; osdRt = null;
            if (osdFs != null) { osdFs.Dispose(); osdFs = null; try { System.IO.File.Delete(OsdPath); } catch { } }
        }
        void OsdUpdate()
        {
            if (!osdCam || !osdRt || osdFs == null || osdBusy || Time.unscaledTime < nextOsd) return;
            nextOsd = Time.unscaledTime + 0.05f; osdBusy = true;
            UnityEngine.Rendering.AsyncGPUReadback.Request(osdRt, 0, TextureFormat.BGRA32, req =>
            {
                osdBusy = false;
                if (req.hasError || osdFs == null) return;
                try
                {
                    var data = req.GetData<byte>().ToArray();
                    osdSeq += 2;
                    var head = new byte[16];
                    BitConverter.GetBytes(0x3144534Fu).CopyTo(head, 0); BitConverter.GetBytes(osdSeq).CopyTo(head, 4);
                    BitConverter.GetBytes(OsdW).CopyTo(head, 8); BitConverter.GetBytes(OsdH).CopyTo(head, 12);
                    osdFs.Position = 0; osdFs.Write(head, 0, 16); osdFs.Write(data, 0, data.Length); osdFs.Write(BitConverter.GetBytes(osdSeq), 0, 4); osdFs.Flush();
                }
                catch (Exception e) { Logger.LogWarning("osd write: " + e.Message); }
            });
        }

        GameObject wall;
        // Liftoff's blank map does not load its ground material (the log says material=none), so Unity's default friction
        // applied: it grips the props and turns the drone flat against anything steep. Give our shapes their own surfaces.
        static PhysicMaterial Surface(float friction) => new PhysicMaterial("BridgeSurface")
        { dynamicFriction = friction, staticFriction = friction, bounciness = 0f, frictionCombine = PhysicMaterialCombine.Minimum, bounceCombine = PhysicMaterialCombine.Minimum };
        PhysicMaterial wallSurface, groundSurface;
        PhysicMaterial WallSurface => wallSurface ? wallSurface : (wallSurface = Surface(0f));
        PhysicMaterial GroundSurface => groundSurface ? groundSurface : (groundSurface = Surface(0.25f));
        // Invisible boundary: a ring of boxes (radius must match BAR.radius_m in the Lua mod) plus a ceiling. Replaces the
        // map's kill volumes, which are disabled with all other colliders.
        void BuildWall(Vector3 centre, float radius, int segs, DroneCollisionMaterial mat)
        {
            wall = new GameObject("BridgeWall"); wall.transform.position = centre;
            float chord = 2f * Mathf.PI * radius / segs * 1.15f;
            for (int i = 0; i < segs; i++)
            {
                float th = i / (float)segs * 2f * Mathf.PI;
                // Lua: UE (X,Y) = (cos, sin) -> Unity (x=sin, z=cos)
                var dir = new Vector3(Mathf.Sin(th), 0f, Mathf.Cos(th));
                var seg = new GameObject("seg" + i); seg.transform.SetParent(wall.transform, false);
                seg.transform.localPosition = dir * radius + Vector3.up * 40f;
                seg.transform.rotation = Quaternion.LookRotation(dir, Vector3.up);
                var bc = seg.AddComponent<BoxCollider>(); bc.size = new Vector3(chord, 400f, 2f);
                var oc = seg.AddComponent<DroneObjectCollider>(); oc.collisionMaterial = mat; bc.material = WallSurface;
            }
            var ceil = new GameObject("ceil"); ceil.transform.SetParent(wall.transform, false); ceil.transform.localPosition = Vector3.up * 130f;
            var cb = ceil.AddComponent<BoxCollider>(); cb.size = new Vector3(radius * 2.2f, 2f, radius * 2.2f);
            var oc2 = ceil.AddComponent<DroneObjectCollider>(); oc2.collisionMaterial = mat; cb.material = WallSurface;
        }

        // ---- map-sized boundary: the Lua mod writes the four corners (Liftoff frame, UE axes, metres) to bounds.txt ----
        static readonly string BoundsPath = System.IO.Path.Combine(Shm.Dir, "bounds.txt");
        float wallY; DroneCollisionMaterial wallMat; string lastBounds; float nextBounds;
        void BoundsUpdate()
        {
            if (Time.unscaledTime < nextBounds || !ground) return;
            nextBounds = Time.unscaledTime + 0.5f;
            string txt;
            try
            {
                if (!System.IO.File.Exists(BoundsPath)) return;
                if ((DateTime.UtcNow - System.IO.File.GetLastWriteTimeUtc(BoundsPath)).TotalSeconds > 60 && lastBounds == null) return; // stale file from an earlier session
                using (var f = new System.IO.FileStream(BoundsPath, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite))
                using (var r = new System.IO.StreamReader(f)) txt = r.ReadToEnd();
            }
            catch { return; }
            if (txt == lastBounds) return;
            var parts = txt.Split(new[] { ' ', (char)10, (char)13 }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 9 || parts[0] != "BND1") return;
            var c = new Vector3[4];
            for (int i = 0; i < 4; i++)
            {
                float lx, ly;
                if (!float.TryParse(parts[1 + i * 2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out lx)) return;
                if (!float.TryParse(parts[2 + i * 2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out ly)) return;
                c[i] = new Vector3(ly, wallY, lx);   // Liftoff frame (UE x, y) -> Unity (x = y, z = x)
            }
            lastBounds = txt;
            BuildWallPoly(c, wallMat);
        }

        void BuildWallPoly(Vector3[] c, DroneCollisionMaterial mat)
        {
            if (wall) UnityEngine.Object.Destroy(wall);
            wall = new GameObject("BridgeWall");
            var centre = (c[0] + c[1] + c[2] + c[3]) * 0.25f;
            wall.transform.position = centre;
            float maxR = 0f;
            for (int i = 0; i < 4; i++)
            {
                var a = c[i] - centre; var b = c[(i + 1) % 4] - centre;
                maxR = Mathf.Max(maxR, new Vector2(a.x, a.z).magnitude);
                var mid = (a + b) * 0.5f;
                var edge = b - a; float len = edge.magnitude;
                var outward = new Vector3(mid.x, 0f, mid.z).normalized;
                var seg = new GameObject("seg" + i); seg.transform.SetParent(wall.transform, false);
                seg.transform.localPosition = mid + outward * 2f + Vector3.up * 40f;     // 4 m thick, inner face on the line
                seg.transform.rotation = Quaternion.LookRotation(outward, Vector3.up);
                var bc = seg.AddComponent<BoxCollider>(); bc.size = new Vector3(len + 8f, 400f, 4f);
                var oc = seg.AddComponent<DroneObjectCollider>(); oc.collisionMaterial = mat; bc.material = WallSurface;
            }
            var ceil = new GameObject("ceil"); ceil.transform.SetParent(wall.transform, false); ceil.transform.localPosition = Vector3.up * 130f;
            var cb = ceil.AddComponent<BoxCollider>(); cb.size = new Vector3(maxR * 2.2f, 2f, maxR * 2.2f);
            var oc2 = ceil.AddComponent<DroneObjectCollider>(); oc2.collisionMaterial = mat; cb.material = WallSurface;
            Logger.LogInfo($"boundary: map-sized wall built, centre ({centre.x:F0},{centre.z:F0}) radius {maxR:F0} m");
        }

        void ExitBlank()
        {
            if (wall) UnityEngine.Object.Destroy(wall);
            lastBounds = null;
            ClearBugs();
            foreach (var t in tiles.Values) { if (t.go) UnityEngine.Object.Destroy(t.go); if (t.mesh) UnityEngine.Object.Destroy(t.mesh); }
            tiles.Clear(); lastTerrSeq = 0; netUp = false; spawnFixed = false;
            if (!blankDone && disabledColliders.Count == 0) return;
            int n = 0;
            foreach (var c in disabledColliders) if (c) { c.enabled = true; n++; }
            disabledColliders.Clear();
            if (ground) UnityEngine.Object.Destroy(ground);
            blankDone = false;
            Logger.LogInfo($"blank world removed: re-enabled {n} colliders");
        }
        System.Diagnostics.ProcessPriorityClass prevPriority; int prevFps, prevVsync;
        float lastFpsT, lastFixed; int lastFpsF;

        void Awake()
        {
            Application.runInBackground = true;
            Logger.LogInfo("runInBackground set true (memory only)");
            harmony = new Harmony("local.bridge.probe");
            if (PatchFocus) { try { PatchFocusChecks(); } catch (Exception e) { Logger.LogError("focus patch: " + e); } }
            SceneManager.sceneLoaded += (s, m) => { Logger.LogInfo($"sceneLoaded {s.name} mode={m}"); EnsureTicker(); };
            SceneManager.sceneUnloaded += s => Logger.LogInfo($"sceneUnloaded {s.name}");
            try { shm = new Shm(); Logger.LogInfo("shm: " + Shm.StatePath); } catch (Exception e) { Logger.LogError("shm: " + e); }
            EnsureTicker(); Logger.LogInfo($"fixedDeltaTime={Time.fixedDeltaTime} gravity={Physics.gravity} solverIter={Physics.defaultSolverIterations}");
        }

        // ---- focus patch: replace every call to Application.get_isFocused in Assembly-CSharp with true ----
        void PatchFocusChecks()
        {
            var asm = typeof(FlightManager).Assembly;
            var tokens = new List<int>();
            using (var mod = ModuleDefinition.ReadModule(asm.Location))
            {
                foreach (var t in mod.GetTypes())
                    foreach (var m in t.Methods)
                    {
                        if (!m.HasBody) continue;
                        foreach (var i in m.Body.Instructions)
                            if ((i.OpCode == Mono.Cecil.Cil.OpCodes.Call || i.OpCode == Mono.Cecil.Cil.OpCodes.Callvirt)
                                && i.Operand is MethodReference mr && mr.Name == "get_isFocused"
                                && mr.DeclaringType.FullName == "UnityEngine.Application")
                            { tokens.Add(m.MetadataToken.ToInt32()); break; }
                    }
            }
            Logger.LogInfo($"focus: {tokens.Count} methods call Application.isFocused");
            var tr = new HarmonyMethod(typeof(Probe).GetMethod(nameof(FocusTranspiler), BindingFlags.Static | BindingFlags.NonPublic));
            foreach (var tok in tokens)
            {
                try
                {
                    var mb = asm.ManifestModule.ResolveMethod(tok);
                    harmony.Patch(mb, transpiler: tr);
                    Logger.LogInfo($"focus: patched {mb.DeclaringType?.Name}.{mb.Name}");
                }
                catch (Exception e) { Logger.LogWarning($"focus: token {tok:X}: {e.Message}"); }
            }
        }

        // Liftoff's own isFocused checks read this: true while the Grounded mod holds the bridge active.
        public static bool FocusOverride() { return BridgeOn || Application.isFocused; }
        public static volatile bool BridgeOn;

        static IEnumerable<CodeInstruction> FocusTranspiler(IEnumerable<CodeInstruction> ins)
        {
            var target = AccessTools.PropertyGetter(typeof(Application), nameof(Application.isFocused));
            foreach (var i in ins)
            {
                if ((i.opcode == System.Reflection.Emit.OpCodes.Call || i.opcode == System.Reflection.Emit.OpCodes.Callvirt) && i.operand as MethodInfo == target)
                    yield return new CodeInstruction(System.Reflection.Emit.OpCodes.Call, AccessTools.Method(typeof(Probe), nameof(FocusOverride))) { labels = i.labels, blocks = i.blocks };
                else yield return i;
            }
        }

        void OnDestroy() { Logger.LogWarning("plugin object destroyed"); }
        void OnDisable() { Logger.LogWarning("plugin object disabled"); }

        GameObject tickerGo;
        void EnsureTicker()
        {
            if (tickerGo) return;
            tickerGo = new GameObject("BridgeProbeTicker");
            tickerGo.hideFlags = HideFlags.HideAndDontSave;
            UnityEngine.Object.DontDestroyOnLoad(tickerGo);
            tickerGo.AddComponent<Ticker>().owner = this;
            Logger.LogInfo("ticker created");
        }

        class Ticker : MonoBehaviour
        {
            public Probe owner;
            void Update() { owner.Update(); }
            void LateUpdate() { owner.Publish(); }
            void OnDestroy() { owner.Logger.LogWarning("ticker destroyed"); }
        }

        FlightManager fmCached; float nextFm; bool armed, crashed, subscribed;

        internal void Update()
        {
            if (Time.unscaledTime >= nextFlag)
            {
                nextFlag = Time.unscaledTime + 0.25f;
                try { UpdateActive(); } catch (Exception e) { Logger.LogError("active: " + e.Message); }
            }
            if (BridgeOn && ground) { try { KeepOnGround(); } catch (Exception e) { Logger.LogError("guard: " + e.Message); } }
            if (BridgeOn) { try { OsdUpdate(); } catch (Exception e) { Logger.LogError("osd: " + e.Message); } }
            if (BridgeOn && ground) { try { BugsUpdate(); } catch (Exception e) { Logger.LogError("bugs: " + e.Message); } }
            if (BridgeOn) { try { TerrainUpdate(); } catch (Exception e) { Logger.LogError("terrain: " + e); } }
            if (BridgeOn) { try { BoundsUpdate(); } catch (Exception e) { Logger.LogError("bounds: " + e); } }
            if (Time.unscaledTime < nextTick) return;
            nextTick = Time.unscaledTime + (BridgeOn ? 2f : 10f);
            try { Tick(); } catch (Exception e) { Logger.LogError("tick: " + e.Message); }
        }

        readonly List<Camera> muted = new List<Camera>();
        void MuteCameras(bool on)
        {
            if (on)
            {
                int n0 = muted.Count;
                foreach (var c in Camera.allCameras)   // only enabled cameras: Liftoff keeps simulating, nothing is drawn
                {
                    if (c && c.name == "UIOverlayCamera") { OsdStart(c); continue; }
                    if (c && c.enabled) { c.enabled = false; muted.Add(c); }
                }
                if (muted.Count != n0) Logger.LogInfo($"muted {muted.Count - n0} cameras (total {muted.Count})");
            }
            else
            {
                OsdStop();
                foreach (var c in muted) if (c) c.enabled = true;
                muted.Clear();
            }
        }

        void UpdateActive()
        {
            bool on = Shm.BridgeActive();
            if (on != BridgeOn)
            {
                BridgeOn = on; Logger.LogInfo("bridge active=" + on);
                if (on) { if (rb) { prevDepen = rb.maxDepenetrationVelocity; rb.maxDepenetrationVelocity = 2f; } } else if (rb && prevDepen > 0f) rb.maxDepenetrationVelocity = prevDepen;
                if (on) { GoHome(); guardUntil = Time.unscaledTime + 5f; }
                if (!on) { MuteCameras(false); try { ExitBlank(); } catch (Exception e) { Logger.LogError("unblank: " + e); } }
                try
                {
                    var proc = System.Diagnostics.Process.GetCurrentProcess();
                    if (on) { prevPriority = proc.PriorityClass; proc.PriorityClass = System.Diagnostics.ProcessPriorityClass.BelowNormal; prevFps = Application.targetFrameRate; prevVsync = QualitySettings.vSyncCount; }
                    else { proc.PriorityClass = prevPriority; Application.targetFrameRate = prevFps; QualitySettings.vSyncCount = prevVsync; }
                }
                catch (Exception e) { Logger.LogWarning("priority/frame cap: " + e.Message); }
            }
            if (on) { MuteCameras(true); Application.targetFrameRate = 100; QualitySettings.vSyncCount = 0; }
            if (!Rewired.ReInput.isReady) return;
            var cfg = Rewired.ReInput.configuration;
            if (on && !rewiredChanged)
            {
                prevIgnore = cfg.ignoreInputWhenAppNotInFocus; cfg.ignoreInputWhenAppNotInFocus = false; rewiredChanged = true;
                Logger.LogInfo($"rewired: ignoreInputWhenAppNotInFocus {prevIgnore} -> false (memory only)");
            }
            else if (!on && rewiredChanged)
            {
                cfg.ignoreInputWhenAppNotInFocus = prevIgnore; rewiredChanged = false;
                Logger.LogInfo($"rewired: ignoreInputWhenAppNotInFocus restored to {prevIgnore}");
            }
            bool block = on && !Application.isFocused;   // real focus: only Liftoff's own assembly is patched
            if (block != keysBlocked)
            {
                keysBlocked = block;
                Rewired.ReInput.controllers.Keyboard.enabled = !block;
                Rewired.ReInput.controllers.Mouse.enabled = !block;
                Logger.LogInfo($"rewired: keyboard and mouse {(block ? "off (Liftoff not focused)" : "on")}");
            }
        }

        float nextFind, nextCam; float guardUntil; bool resetting;
        void RefreshDrone()
        {
            // cheap every frame: no scene-wide searches unless something is missing (they cost milliseconds with 140k colliders)
            if (!fmCached && Time.unscaledTime >= nextFind) { nextFind = Time.unscaledTime + 1f; fmCached = UnityEngine.Object.FindObjectOfType<FlightManager>(); subscribed = false; }
            if (fmCached && !subscribed)
            {
                subscribed = true;
                fmCached.onPlayerDroneArmed += () => { armed = true; crashed = false; };
                fmCached.onDroneCrashed += () => { crashed = true; };
                fmCached.onDroneResetStart += () => { armed = false; crashed = false; resetting = true; };
                fmCached.onDroneResetDone += () => { resetting = false; SaveHome(); guardUntil = Time.unscaledTime + 5f; };
            }
            object drone = fmCached ? fmCached.CurrentDrone : null;
            if (!ReferenceEquals(drone, lastDrone))
            {
                lastDrone = drone; rb = drone != null ? FindRigidbody(drone) : null; droneCensusDone = BridgeOn; flightCam = null;
                homeKnown = false; if (rb) { SaveHome(); guardUntil = Time.unscaledTime + 5f; }
            }
            if (!flightCam && rb && Time.unscaledTime >= nextCam)
            {
                nextCam = Time.unscaledTime + 0.5f;
                foreach (var c in rb.transform.root.GetComponentsInChildren<Camera>(true)) if (c.name == "FlightCamera") { flightCam = c; break; }
                if (!flightCam) foreach (var c in Resources.FindObjectsOfTypeAll<Camera>()) if (c.name == "FlightCamera" && c.gameObject.scene.IsValid()) { flightCam = c; break; }
            }
            if (drone != null && !droneCensusDone && rb != null) { droneCensusDone = true; Census(fmCached, drone); }
            if (BridgeOn && rb && !blankDone) { blankDone = true; try { EnterBlank(); } catch (Exception e) { Logger.LogError("blank: " + e); } }
        }

        internal void Publish()
        {
            if (shm == null) return;
            try
            {
                RefreshDrone();
                var s = new Shm.Sample { Time = Time.unscaledTimeAsDouble, Frame = (ulong)Time.frameCount };
                if (rb && flightCam)
                {
                    var t = flightCam.transform; var q = t.rotation; var p = t.position;
                    PoseMath.ToUe(p.x, p.y, p.z, out s.CamX, out s.CamY, out s.CamZ);
                    PoseMath.UeRotator(q.x, q.y, q.z, q.w, out s.Pitch, out s.Yaw, out s.Roll);
                    s.FovV = flightCam.fieldOfView;
                    var dp = rb.position; var dv = rb.velocity; var dw = rb.angularVelocity;
                    PoseMath.ToUe(dp.x, dp.y, dp.z, out s.DX, out s.DY, out s.DZ);
                    PoseMath.ToUe(dv.x, dv.y, dv.z, out s.VX, out s.VY, out s.VZ);
                    PoseMath.ToUe(dw.x, dw.y, dw.z, out s.WX, out s.WY, out s.WZ);
                    s.Mass = rb.mass;
                    s.Flags = 1u | (armed ? 2u : 0u) | (crashed ? 4u : 0u) | (resetting ? 8u : 0u);
                }
                if (!(rb && flightCam) && resetting) s.Flags = 8u;
                shm.Write(s);
            }
            catch (Exception e) { if (tickN++ < 3) Logger.LogError("publish: " + e); }
        }

        void Tick()
        {
            var sb = new StringBuilder();
            sb.Append($"focused={Application.isFocused} bridge={BridgeOn} bg={Application.runInBackground} ts={Time.timeScale:F3} armed={armed} crashed={crashed}");
            if (Rewired.ReInput.isReady && Rewired.ReInput.controllers.joystickCount > 0 && !joyLogged)
            {
                joyLogged = true; var j = Rewired.ReInput.controllers.Joysticks[0];
                Logger.LogInfo($"rewired: joystick0 '{j.name}' axes={j.axisCount}");
            }
            if (rb) sb.Append($" pos={rb.position:F2} vel={rb.velocity.magnitude:F2}");
            float dtT = Time.unscaledTime - lastFpsT; if (dtT > 0.1f) { sb.Append($" fps={(Time.frameCount - lastFpsF) / dtT:F0} fixedHz={(Time.fixedTime - lastFixed) / dtT * 100f:F0}%"); }
            lastFpsT = Time.unscaledTime; lastFpsF = Time.frameCount; lastFixed = Time.fixedTime;
            Logger.LogInfo(sb.ToString());
        }

        Rigidbody FindRigidbody(object drone)
        {
            foreach (var f in drone.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                if (typeof(Rigidbody).IsAssignableFrom(f.FieldType) && f.GetValue(drone) is Rigidbody r && r) return r;
            foreach (var p in drone.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                if (typeof(Rigidbody).IsAssignableFrom(p.PropertyType) && p.GetIndexParameters().Length == 0
                    && p.GetValue(drone, null) is Rigidbody r && r) return r;
            return null;
        }

        void Census(FlightManager fm, object drone)
        {
            var L = Logger;
            L.LogInfo("=== drone census ===");
            L.LogInfo($"drone type={drone.GetType().Name}; rigidbody={(rb ? rb.name : "NOT FOUND")}");
            if (rb)
            {
                L.LogInfo($"rb mass={rb.mass} drag={rb.drag} angDrag={rb.angularDrag} interp={rb.interpolation} cdm={rb.collisionDetectionMode} maxAngVel={rb.maxAngularVelocity}");
                foreach (var c in rb.GetComponentsInChildren<Collider>(true))
                    L.LogInfo($"  rb collider {c.GetType().Name} '{c.name}' layer={LayerMask.LayerToName(c.gameObject.layer)} trigger={c.isTrigger} enabled={c.enabled}");
            }
            foreach (var f in drone.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                var v = f.GetValue(drone);
                if (v is Transform t) L.LogInfo($"  field {f.Name}: Transform '{t.name}' pos={t.position:F2}");
                else if (v is Component co) L.LogInfo($"  field {f.Name}: {co.GetType().Name} on '{co.name}'");
            }
            L.LogInfo("-- cameras --");
            foreach (var c in Camera.allCameras)
                L.LogInfo($"  cam '{c.name}' fov={c.fieldOfView:F1} depth={c.depth} rt={(c.targetTexture ? c.targetTexture.width + "x" + c.targetTexture.height : "screen")} " +
                          $"localEuler={c.transform.localEulerAngles:F1} parent='{(c.transform.parent ? c.transform.parent.name : "-")}' mask={c.cullingMask:X}");
            L.LogInfo("-- canvases --");
            int n = 0;
            foreach (var cv in UnityEngine.Object.FindObjectsOfType<Canvas>())
            {
                if (cv.rootCanvas != cv) continue;
                L.LogInfo($"  canvas '{cv.name}' mode={cv.renderMode} cam={(cv.worldCamera ? cv.worldCamera.name : "-")} sort={cv.sortingOrder} enabled={cv.enabled} active={cv.gameObject.activeInHierarchy}");
                if (++n > 25) break;
            }
            L.LogInfo("-- drone collider component census --");
            L.LogInfo($"  DroneObjectCollider={UnityEngine.Object.FindObjectsOfType<DroneObjectCollider>().Length} DroneTerrainCollider={UnityEngine.Object.FindObjectsOfType<DroneTerrainCollider>().Length} " +
                      $"DroneSoftCollider={UnityEngine.Object.FindObjectsOfType<DroneSoftCollider>().Length} DroneStickCollider={UnityEngine.Object.FindObjectsOfType<DroneStickCollider>().Length} " +
                      $"DroneKillCollider={UnityEngine.Object.FindObjectsOfType<DroneKillCollider>().Length}");
            foreach (var m in Resources.FindObjectsOfTypeAll<DroneCollisionMaterial>())
                L.LogInfo($"  DroneCollisionMaterial '{m.name}' hardDmg={m.hardCollImmediateDamage} softDps={m.softCollDamagePerSecond} signalBlock={m.signalBlock} phys={(m.physicsMaterial ? m.physicsMaterial.name : "-")}");
            foreach (var oc in UnityEngine.Object.FindObjectsOfType<DroneObjectCollider>().Take(6))
                L.LogInfo($"  DroneObjectCollider on '{oc.name}' layer={LayerMask.LayerToName(oc.gameObject.layer)} mat={(oc.collisionMaterial ? oc.collisionMaterial.name : "-")} colliders={oc.GetComponents<Collider>().Length}");
            var layers = new StringBuilder();
            for (int i = 0; i < 32; i++) { var nm = LayerMask.LayerToName(i); if (!string.IsNullOrEmpty(nm)) layers.Append(i).Append('=').Append(nm).Append(' '); }
            L.LogInfo("layers: " + layers);
            L.LogInfo($"scene active={SceneManager.GetActiveScene().name} loaded={SceneManager.sceneCount}");
            L.LogInfo("=== end census ===");
        }
    }
}
