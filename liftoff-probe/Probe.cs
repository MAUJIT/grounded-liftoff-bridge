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
        bool prevIgnore; bool rewiredChanged;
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
            DroneCollisionMaterial mat = null;
            foreach (var m in Resources.FindObjectsOfTypeAll<DroneCollisionMaterial>()) if (m.name == "TerrainDirtBrown01") { mat = m; break; }
            ground = new GameObject("BridgeGround");
            ground.transform.position = new Vector3(rb.position.x, groundY - 1f, rb.position.z);
            var box = ground.AddComponent<BoxCollider>(); box.size = new Vector3(8000f, 2f, 8000f);
            var oc = ground.AddComponent<DroneObjectCollider>(); oc.collisionMaterial = mat;
            if (mat && mat.physicsMaterial) box.material = mat.physicsMaterial;
            Logger.LogInfo($"blank world: disabled {n} colliders, ground plane at y={groundY:F2} material={(mat ? mat.name : "none")}");
        }

        void ExitBlank()
        {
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
                    if (c && c.enabled) { c.enabled = false; muted.Add(c); }
                if (muted.Count != n0) Logger.LogInfo($"muted {muted.Count - n0} cameras (total {muted.Count})");
            }
            else
            {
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
        }

        void RefreshDrone()
        {
            if (Time.unscaledTime < nextFm) return;
            nextFm = Time.unscaledTime + 0.5f;
            fmCached = UnityEngine.Object.FindObjectOfType<FlightManager>();
            if (!flightCam)
                foreach (var c in Resources.FindObjectsOfTypeAll<Camera>()) if (c.name == "FlightCamera" && c.gameObject.scene.IsValid()) { flightCam = c; break; }
            if (fmCached != null && !subscribed)
            {
                subscribed = true;
                fmCached.onPlayerDroneArmed += () => { armed = true; crashed = false; };
                fmCached.onDroneCrashed += () => { crashed = true; };
                fmCached.onDroneResetStart += () => { armed = false; crashed = false; };
            }
            object drone = fmCached != null ? fmCached.CurrentDrone : null;
            if (!ReferenceEquals(drone, lastDrone)) { lastDrone = drone; rb = drone != null ? FindRigidbody(drone) : null; droneCensusDone = false; }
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
                    s.Flags = 1u | (armed ? 2u : 0u) | (crashed ? 4u : 0u);
                }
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
