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
        bool rewiredDone, droneCensusDone, joyLogged;
        object lastDrone;
        Rigidbody rb;
        Harmony harmony;

        void Awake()
        {
            Application.runInBackground = true;
            Logger.LogInfo("runInBackground set true (memory only)");
            harmony = new Harmony("local.bridge.probe");
            if (PatchFocus) { try { PatchFocusChecks(); } catch (Exception e) { Logger.LogError("focus patch: " + e); } }
            SceneManager.sceneLoaded += (s, m) => { Logger.LogInfo($"sceneLoaded {s.name} mode={m}"); EnsureTicker(); };
            SceneManager.sceneUnloaded += s => Logger.LogInfo($"sceneUnloaded {s.name}");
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

        static IEnumerable<CodeInstruction> FocusTranspiler(IEnumerable<CodeInstruction> ins)
        {
            var target = AccessTools.PropertyGetter(typeof(Application), nameof(Application.isFocused));
            foreach (var i in ins)
            {
                if ((i.opcode == System.Reflection.Emit.OpCodes.Call || i.opcode == System.Reflection.Emit.OpCodes.Callvirt) && i.operand as MethodInfo == target)
                    yield return new CodeInstruction(System.Reflection.Emit.OpCodes.Ldc_I4_1) { labels = i.labels, blocks = i.blocks };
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
            void OnDestroy() { owner.Logger.LogWarning("ticker destroyed"); }
        }

        internal void Update()
        {
            if (Time.unscaledTime < nextTick) return;
            nextTick = Time.unscaledTime + 1f;
            try { Tick(); } catch (Exception e) { Logger.LogError("tick: " + e.Message); }
        }

        void Tick()
        {
            var sb = new StringBuilder();
            sb.Append($"focused={Application.isFocused} bg={Application.runInBackground} ts={Time.timeScale:F3}");

            if (!rewiredDone && Rewired.ReInput.isReady)
            {
                rewiredDone = true;
                var cfg = Rewired.ReInput.configuration;
                Logger.LogInfo($"rewired: ignoreInputWhenAppNotInFocus was {cfg.ignoreInputWhenAppNotInFocus}; setting false");
                cfg.ignoreInputWhenAppNotInFocus = false;
                Logger.LogInfo($"rewired: joysticks={Rewired.ReInput.controllers.joystickCount}");
            }
            if (Rewired.ReInput.isReady && Rewired.ReInput.controllers.joystickCount > 0)
            {
                var j = Rewired.ReInput.controllers.Joysticks[0];
                if (!joyLogged) { joyLogged = true; Logger.LogInfo($"rewired: joystick0 '{j.name}' axes={j.axisCount} hw={j.hardwareName}"); }
                sb.Append(" axes=");
                for (int a = 0; a < Math.Min(j.axisCount, 8); a++) sb.Append(j.GetAxisRaw(a).ToString("F2")).Append(',');
            }

            var fm = UnityEngine.Object.FindObjectOfType<FlightManager>();
            object drone = fm != null ? fm.CurrentDrone : null;
            if (drone != null)
            {
                if (!ReferenceEquals(drone, lastDrone)) { lastDrone = drone; rb = FindRigidbody(drone); droneCensusDone = false; }
                if (rb != null)
                    sb.Append($" pos={rb.position:F2} vel={rb.velocity:F2} angv={rb.angularVelocity.magnitude:F2}");
                if (!droneCensusDone) { droneCensusDone = true; Census(fm, drone); }
            }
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
            fm.onDroneResetStart += () => L.LogInfo("event: onDroneResetStart");
            fm.onDroneResetDone += () => L.LogInfo("event: onDroneResetDone");
            fm.onDroneCrashed += () => L.LogInfo("event: onDroneCrashed");
            fm.onPlayerDroneArmed += () => L.LogInfo("event: onPlayerDroneArmed");
            L.LogInfo("=== end census ===");
        }
    }
}
