-- Grounded x Liftoff bridge, ghost-flight prototype (UE4SS Lua). Solo play only.
-- F8 start/stop FPV view, F9 re-zero (put the ghost back at the character), F10 emergency restore.
-- Reads %LOCALAPPDATA%\grounded-liftoff-bridge\state.bin written by the Liftoff plugin (docs/protocol.md).
-- Memory-only changes: view target, input ignore flags, HUD visibility, autosave pause, can-be-damaged flag.
-- Everything is put back on stop. Nothing is written to Grounded's saves or settings.

local UEH = require("UEHelpers")

local CFG = {
    terrain       = true,
    world_scale   = 200 / 175,  -- s = capsule height (200 cm) / 175 cm; 1 Liftoff metre = 100*s cm
    start_forward = 150,        -- cm in front of the character where the ghost starts
    aspect        = 16 / 9,     -- display aspect, to turn Liftoff's vertical FOV into UE's horizontal FOV
    fov_mult      = 1.0,
    max_hfov      = 150,
    roll_sign     = 1,          -- flip to -1 if the horizon banks the wrong way
    stale_after   = 1.5,        -- seconds without a new Liftoff frame before holding position
    hide_hud      = true,
    pause_autosave= true,
    invulnerable  = true,
}

local DIR   = (os.getenv("LOCALAPPDATA") or ".") .. "\\grounded-liftoff-bridge\\"
local STATE = DIR .. "state.bin"
local FLAG  = DIR .. "active.flag"

local S = { running = false, busy = false }

local function log(fmt, ...) print(string.format("[Bridge] " .. fmt .. "\n", ...)) end
local function try(label, f, ...)
    local ok, r = pcall(f, ...)
    if not ok then log("%s: ERROR %s", label, tostring(r)) end
    return ok and r or nil
end

-- ---------- state reader (seqlock, docs/protocol.md) ----------
local rf -- kept open: reopening the file ~100x a second can trigger antivirus scans and hitches
local function readState()
    if not rf then
        rf = io.open(STATE, "rb")
        if not rf then return nil, "no file" end
        rf:setvbuf("no")
    end
    rf:seek("set", 0)
    local d = rf:read(256)
    if not d or #d < 256 then return nil, "short" end
    local magic, ver, seq, flags = string.unpack("<I4I4I4I4", d, 1)
    local seqEnd = string.unpack("<I4", d, 253)
    if magic ~= 0x47445242 or ver ~= 1 then return nil, "bad header" end
    if seq ~= seqEnd or seq % 2 == 1 then return nil, "torn" end
    local t, frame = string.unpack("<dI8", d, 17)
    local cx, cy, cz, pitch, yaw, roll, fov = string.unpack("<fffffff", d, 33)
    local dx, dy, dz, vx, vy, vz = string.unpack("<ffffff", d, 65)
    return { seq = seq, flags = flags, t = t, frame = frame, cx = cx, cy = cy, cz = cz,
             pitch = pitch, yaw = yaw, roll = roll, fov = fov, dx = dx, dy = dy, dz = dz, vx = vx, vy = vy, vz = vz }
end

local function touchFlag()
    local f = io.open(FLAG, "wb")
    if f then f:write(tostring(os.time())); f:close() end
end

local function num(v)
    if type(v) == "number" then return v end
    local ok, r = pcall(function() return v:get() end)
    if ok and type(r) == "number" then return r end
    return tonumber(tostring(v)) or 0
end
local function rad(d) return d * math.pi / 180 end


-- ---------- terrain sampler: line-trace Grounded's ground around the drone, publish a height grid ----------
-- Cells are on a Liftoff-axis grid (UE-ordered axes, metres). The plugin turns the grid into mesh colliders.
local TERR = { enabled = true, N = 48, C = 1.5, per_step = 40, budget_ms = 3, publish_every = 0.25, retrace = 3 }
local TERR_PATH = (os.getenv("LOCALAPPDATA") or ".") .. "/grounded-liftoff-bridge/terrain.bin"
local ksl_obj
local function KSL()
    if not (ksl_obj and ksl_obj:IsValid()) then ksl_obj = StaticFindObject("/Script/Engine.Default__KismetSystemLibrary") end
    return ksl_obj
end
local function unwrap(x)
    local ok, r = pcall(function() return x:get() end)
    if ok and r ~= nil then return r end
    return x
end
local terrOffsets
local function terrInit()
    terrOffsets = {}
    local h = math.floor(TERR.N / 2)
    for di = -h, h - 1 do for dj = -h, h - 1 do terrOffsets[#terrOffsets + 1] = { di, dj, di * di + dj * dj } end end
    table.sort(terrOffsets, function(a, b) return a[3] < b[3] end)
end

local function traceCell(X, Y, topZ, bottomZ, wc)
    -- X,Y,topZ,bottomZ in UE cm; returns the first Pawn-blocking surface z (cm) or nil
    local z0 = topZ
    for _ = 1, TERR.retrace + 1 do
        local hit = {}
        local ok = KSL():LineTraceSingle(wc, { X = X, Y = Y, Z = z0 }, { X = X, Y = Y, Z = bottomZ }, 0, false, {}, 0, hit, true,
            { R = 1, G = 0, B = 0, A = 1 }, { R = 0, G = 1, B = 0, A = 1 }, 0)
        if not ok then return nil end
        local z = num(hit.ImpactPoint.Z)
        local comp = unwrap(hit.Component)
        local blocks = true
        if comp and comp:IsValid() then
            local okr, resp = pcall(function() return comp:GetCollisionResponseToChannel(3) end)
            blocks = not (okr and resp ~= 2)
        end
        if blocks then return z end
        z0 = z - 2
    end
    return nil
end

local function terrainStep(st, k, ca, sa)
    if not TERR.enabled then return end
    if not terrOffsets then terrInit() end
    local T = S.terr
    if not T then T = { h = {}, seq = 0, lastPub = 0, ci = 0, cj = 0 }; S.terr = T end
    local C, N = TERR.C, TERR.N
    T.ci, T.cj = math.floor(st.cx / C), math.floor(st.cy / C)
    local wc = S.pc   -- UEH.GetWorldContextObject() searches all objects every call (~30 ms); the controller works as a context
    local done, tried = 0, 0
    local range = math.floor(N / 2)
    for _, o in ipairs(terrOffsets) do
        local i, j = T.ci + o[1], T.cj + o[2]
        local key = i * 100003 + j
        if T.h[key] == nil then
            local X, Y = (i + 0.5) * C, (j + 0.5) * C
            local rx, ry = X - S.ref.x, Y - S.ref.y
            local ux = S.base.x + (rx * ca - ry * sa) * k
            local uy = S.base.y + (rx * sa + ry * ca) * k
            local topZ = S.base.z + (st.cz - S.ref.z) * k + 1500
            local z = traceCell(ux, uy, topZ, topZ - 6000, wc)
            T.h[key] = z and (S.ref.z + (z - S.base.z) / k) or false
            done = done + 1
            if done >= TERR.per_step or (os.clock() - S.t0) * 1000 > TERR.budget_ms then break end
        end
    end
    -- evict cells far outside the window
    T.evict = (T.evict or 0) + 1
    if T.evict % 40 == 0 then
        for key in pairs(T.h) do
            local i = math.floor((key + 50000) / 100003); local j = key - i * 100003
            if math.abs(i - T.ci) > range + 4 or math.abs(j - T.cj) > range + 4 then T.h[key] = nil end
        end
    end
    local now = os.clock()
    if done > 0 and now - T.lastPub > TERR.publish_every then
        T.lastPub = now
        T.seq = T.seq + 2
        local i0, j0 = T.ci - range, T.cj - range
        local parts = { string.pack("<I4I4i4i4I4f", 0x314E5254, T.seq, i0, j0, N, C) }
        for di = 0, N - 1 do
            local row = {}
            for dj = 0, N - 1 do
                local v = T.h[(i0 + di) * 100003 + (j0 + dj)]
                row[#row + 1] = string.pack("<f", v or -1e9)
            end
            parts[#parts + 1] = table.concat(row)
        end
        parts[#parts + 1] = string.pack("<I4", T.seq)
        local data = table.concat(parts)
        if not T.f then
            T.f = io.open(TERR_PATH, "wb"); if T.f then T.f:close() end
            T.f = io.open(TERR_PATH, "r+b")
            if T.f then T.f:setvbuf("no") end
        end
        if T.f then T.f:seek("set", 0); T.f:write(data) end
        if not T.logged then T.logged = true; log("terrain: publishing %dx%d grid, cell %.1f m, %d bytes", N, N, C, #data) end
    end
end


-- ---------- creatures: publish nearby capsules so the drone can hit them (bugs.bin, 'BUG1') ----------
local BUGS = { enabled = true, max = 24, radius_cm = 6000, every = 0.1, budget_ms = 2 }
local BUGS_PATH = (os.getenv("LOCALAPPDATA") or ".") .. "/grounded-liftoff-bridge/bugs.bin"
local creatures = {}   -- address -> { obj = , r = , hh = }
local function addCreature(obj)
    local ok = pcall(function()
        if obj and obj:IsValid() then creatures[obj:GetAddress()] = creatures[obj:GetAddress()] or { obj = obj } end
    end)
end
local creatureHooked = false

local function bugsStep(st, k, ca, sa)
    if not BUGS.enabled then return end
    local B = S.bugs
    if not B then
        B = { last = 0, seq = 0 }
        S.bugs = B
        if not creatureHooked then creatureHooked = true; pcall(NotifyOnNewObject, "/Script/Maine.SurvivalCreature", function(obj) addCreature(obj) end) end
        local ok, all = pcall(FindAllOf, "SurvivalCreature")
        if ok and all then for _, o in ipairs(all) do addCreature(o) end end
        log("bugs: %d creatures known", (function() local n = 0 for _ in pairs(creatures) do n = n + 1 end return n end)())
    end
    local now = os.clock()
    if now - B.last < BUGS.every then return end
    B.last = now
    local t0 = os.clock()
    local px = S.base.x + ((st.cx - S.ref.x) * ca - (st.cy - S.ref.y) * sa) * k
    local py = S.base.y + ((st.cx - S.ref.x) * sa + (st.cy - S.ref.y) * ca) * k
    local recs, n = {}, 0
    local dead = {}
    local r2 = BUGS.radius_cm * BUGS.radius_cm
    for addr, c in pairs(creatures) do
        local obj = c.obj
        if not (obj and obj:IsValid()) then dead[#dead + 1] = addr
        else
            local ok, rec = pcall(function()
                if obj == S.pawn then return nil end
                local l = obj:K2_GetActorLocation()
                local dx, dy = l.X - px, l.Y - py
                if dx * dx + dy * dy > r2 then return nil end
                if not c.r then
                    local cap = obj.CapsuleComponent
                    c.r, c.hh = cap:GetScaledCapsuleRadius(), cap:GetScaledCapsuleHalfHeight()
                end
                local rx, ry = (l.X - S.base.x) / k, (l.Y - S.base.y) / k
                local lx, ly = rx * ca + ry * sa, -rx * sa + ry * ca
                return string.pack("<I8ffffff", addr, S.ref.x + lx, S.ref.y + ly, S.ref.z + (l.Z - S.base.z) / k, c.r / k, c.hh / k, 0)
            end)
            if ok and rec then recs[#recs + 1] = rec; n = n + 1 end
            if n >= BUGS.max or (os.clock() - t0) * 1000 > BUGS.budget_ms then break end
        end
    end
    for _, a in ipairs(dead) do creatures[a] = nil end
    B.seq = B.seq + 2
    local data = string.pack("<I4I4I4", 0x31475542, B.seq, n) .. table.concat(recs) .. string.pack("<I4", B.seq)
    if not B.f then
        B.f = io.open(BUGS_PATH, "wb"); if B.f then B.f:close() end
        B.f = io.open(BUGS_PATH, "r+b"); if B.f then B.f:setvbuf("no") end
    end
    if B.f then
        B.f:seek("set", 0); B.f:write(data)
        if #data < (B.lastLen or 0) then B.f:write(string.rep("\0", (B.lastLen or 0) - #data)) end
        B.lastLen = #data
    end
end


-- ---------- visible barrier: a ring of tall posts at the edge of the flyable area (the plugin builds the matching wall) ----------
local BAR = { enabled = true, radius_m = 60, posts = 48, height_cm = 3000, thickness = 0.35 }
local function barrierSpawn(k, ca, sa)
    if not BAR.enabled then return end
    S.posts = {}
    local mesh = StaticFindObject("/Engine/BasicShapes/Cylinder.Cylinder")
    if not (mesh and mesh:IsValid()) then
        local ok, m = pcall(function() return LoadAsset and LoadAsset("/Engine/BasicShapes/Cylinder.Cylinder") end)
        mesh = ok and m or nil
    end
    if not (mesh and mesh:IsValid()) then log("barrier: cylinder mesh not found, no visible barrier") return end
    local world = UEH.GetWorld()
    local cls = StaticFindObject("/Script/Engine.StaticMeshActor")
    for i = 1, BAR.posts do
        local a = world:SpawnActor(cls, { X = S.base.x, Y = S.base.y, Z = S.base.z }, { Pitch = 0, Yaw = 0, Roll = 0 })
        if a and a:IsValid() then
            pcall(function()
                local c = a.StaticMeshComponent
                c:SetMobility(2)
                c:SetStaticMesh(mesh)
                c:SetCollisionEnabled(0)
                a:SetActorScale3D({ X = BAR.thickness, Y = BAR.thickness, Z = BAR.height_cm / 100 })
            end)
            S.posts[#S.posts + 1] = a
        end
    end
    log("barrier: %d posts spawned", #S.posts)
end
local function barrierPlace(k, ca, sa)
    if not S.posts or not S.barRef then return end
    local R = BAR.radius_m
    for i, a in ipairs(S.posts) do
        if a and a:IsValid() then
            local th = (i - 1) / BAR.posts * 2 * math.pi
            local lx, ly = S.barRef.x - S.ref.x + R * math.cos(th), S.barRef.y - S.ref.y + R * math.sin(th)
            local ux = S.base.x + (lx * ca - ly * sa) * k
            local uy = S.base.y + (lx * sa + ly * ca) * k
            a:K2_SetActorLocation({ X = ux, Y = uy, Z = S.base.z + BAR.height_cm / 2 - 500 }, false, {}, true)
        end
    end
end
local function barrierClear()
    if S.posts then for _, a in ipairs(S.posts) do pcall(function() if a:IsValid() then a:K2_DestroyActor() end end) end end
    S.posts = nil
end

-- ---------- per-frame update (game thread) ----------
local function step()
    if not S.running then return end
    local t0 = os.clock()
    S.t0 = t0
    local st, why = readState()
    local now = os.clock()
    if not st then
        S.lastWhy = why
        return
    end
    local resetting = math.floor(st.flags / 8) % 2 == 1
    if resetting ~= (S.faded or false) then
        S.faded = resetting
        pcall(function()
            local cm = S.pc.PlayerCameraManager
            if resetting then cm:StartCameraFade(0.0, 1.0, 0.25, { R = 0, G = 0, B = 0, A = 1 }, false, true)
            else cm:StartCameraFade(1.0, 0.0, 0.5, { R = 0, G = 0, B = 0, A = 1 }, false, false) end
        end)
    end
    if st.flags % 2 == 0 then S.noDrone = true return end
    S.noDrone = false
    if S.lastT ~= st.t then S.lastT = st.t; S.lastNew = now end
    local stale = (now - (S.lastNew or now)) > CFG.stale_after
    if stale then
        if not S.warnedStale then S.warnedStale = true; log("Liftoff frames stopped (menu, pause or closed); holding the camera") end
        return
    end
    S.warnedStale = false

    if not S.ref or S.rezero then
        S.ref = { x = st.cx, y = st.cy, z = st.cz, yaw = st.yaw }
        if S.terr then S.terr.h = {} end
        S.rezero = false
        local pawn = S.pc.Pawn
        local loc = pawn:K2_GetActorLocation()
        local half = S.capsuleHalf
        local yawP = S.pc:GetControlRotation().Yaw
        S.baseYaw = yawP
        S.base = { x = loc.X + math.cos(rad(yawP)) * CFG.start_forward,
                   y = loc.Y + math.sin(rad(yawP)) * CFG.start_forward,
                   z = loc.Z - half }
        S.yawOff = yawP - st.yaw
        S.needBar = true
        log("reference set: base=(%.0f,%.0f,%.0f) cm yawOff=%.1f deg; liftoff cam=(%.2f,%.2f,%.2f) m yaw=%.1f",
            S.base.x, S.base.y, S.base.z, S.yawOff, st.cx, st.cy, st.cz, st.yaw)
    end

    local rx, ry, rz = st.cx - S.ref.x, st.cy - S.ref.y, st.cz - S.ref.z
    local a = rad(S.yawOff)
    local ca, sa = math.cos(a), math.sin(a)
    local k = 100 * CFG.world_scale
    local px = S.base.x + (rx * ca - ry * sa) * k
    local py = S.base.y + (rx * sa + ry * ca) * k
    local pz = S.base.z + rz * k

    local cam = S.cam
    cam:K2_SetActorLocation({ X = px, Y = py, Z = pz }, false, {}, true)
    cam:K2_SetActorRotation({ Pitch = st.pitch, Yaw = st.yaw + S.yawOff, Roll = st.roll * CFG.roll_sign }, true)

    local v = math.rad(st.fov * CFG.fov_mult)
    local h = math.deg(2 * math.atan(math.tan(v / 2) * CFG.aspect))
    if h > CFG.max_hfov then h = CFG.max_hfov elseif h < 5 then h = 5 end
    S.cam.CameraComponent.FieldOfView = h
    if S.needBar then
        S.needBar = false
        if not S.posts then S.barRef = { x = S.ref.x, y = S.ref.y }; local okb, eb = pcall(barrierSpawn, k, ca, sa); if not okb then log('barrier error: %s', tostring(eb)) end end
        pcall(barrierPlace, k, ca, sa)
    end
    local tt0 = os.clock()
    if CFG.terrain then local ok, e = pcall(terrainStep, st, k, ca, sa); if not ok and not S.terrErr then S.terrErr = true; log('terrain error: %s', tostring(e)) end end
    S.terrMs = (S.terrMs or 0) + (os.clock() - tt0) * 1000
    if BUGS.enabled then local okb, eb = pcall(bugsStep, st, k, ca, sa); if not okb and not S.bugErr then S.bugErr = true; log('bugs error: %s', tostring(eb)) end end

    S.frames = (S.frames or 0) + 1
    local dt = (os.clock() - t0) * 1000
    S.sumMs = (S.sumMs or 0) + dt
    S.maxMs = math.max(S.maxMs or 0, dt)
    S.winN = (S.winN or 0) + 1
    S.winFrame0 = S.winFrame0 or st.frame
    if now - (S.lastLog or 0) > 5 then
        log("flying: cam=(%.0f,%.0f,%.0f) rot=(%.1f,%.1f,%.1f) hfov=%.0f frames=%d | step avg %.2f ms (terrain %.2f) max %.2f ms, %.0f steps/s, liftoff %.0f fps",
            px, py, pz, st.pitch, st.yaw + S.yawOff, st.roll, h, S.frames, S.sumMs / S.winN, (S.terrMs or 0) / S.winN, S.maxMs or 0, S.winN / math.max(now - (S.lastLog or now - 5), 0.1),
            (st.frame - S.winFrame0) / math.max(now - (S.lastLog or now - 5), 0.1))
        S.lastLog, S.sumMs, S.maxMs, S.winN, S.winFrame0, S.terrMs = now, 0, 0, 0, st.frame, 0
        if CFG.hide_hud and S.hud and S.hud:IsValid() and S.hud:GetVisibility() ~= 1 then S.hud:SetVisibility(1) end
    end
end

-- ---------- start / stop ----------
local function restore()
    if S.faded then pcall(function() S.pc.PlayerCameraManager:StopCameraFade() end) end
    local pc = S.pc
    if S.cam and S.cam:IsValid() then
        if pc and pc:IsValid() and S.pawn and S.pawn:IsValid() then
            try("view target back", function() pc:SetViewTargetWithBlend(S.pawn, 0.0, 0, 0.0, false) end)
        end
        try("destroy cam", function() S.cam:K2_DestroyActor() end)
    end
    if S.lockedInput and pc and pc:IsValid() then
        try("unlock move", function() pc:SetIgnoreMoveInput(false) end)
        try("unlock look", function() pc:SetIgnoreLookInput(false) end)
    end
    if S.hud and S.hud:IsValid() and S.hudPrev ~= nil then try("hud", function() S.hud:SetVisibility(S.hudPrev) end) end
    if S.slm and S.slm:IsValid() and S.pausedSave then try("unpause save", function() S.slm:UnpauseSave() end) end
    if S.pawn and S.pawn:IsValid() and S.damagePrev ~= nil then try("damage flag", function() S.pawn.bCanBeDamaged = S.damagePrev end) end
    os.remove(FLAG)
end

local function stop(reason)
    if not S.running then return end
    S.running = false
    log("stopping (%s)", reason or "user")
    try("restore", restore)
    if rf then rf:close(); rf = nil end
    if S.terr and S.terr.f then S.terr.f:close() end
    if S.bugs and S.bugs.f then S.bugs.f:close() end
    barrierClear()
    os.remove(TERR_PATH); os.remove(BUGS_PATH)
    S.cam, S.ref, S.base, S.hud, S.slm = nil, nil, nil, nil, nil
    S.lockedInput, S.pausedSave, S.damagePrev, S.hudPrev = nil, nil, nil, nil
    log("stopped; view, input, HUD, autosave and damage flag restored")
end

local function start()
    if S.running then return end
    local pc = UEH.GetPlayerController()
    if not (pc and pc:IsValid()) then log("no player controller (not in a world)") return end
    local pawn = pc.Pawn
    if not (pawn and pawn:IsValid()) then log("no pawn") return end
    local st = readState()
    if not st or st.flags % 2 == 0 then
        log("no Liftoff data yet. Start Liftoff, enter Free Flight, then press F8 again.")
        return
    end
    S = { running = true, busy = false, pc = pc, pawn = pawn }
    touchFlag()
    S.capsuleHalf = try("capsule", function() return pawn.CapsuleComponent:GetScaledCapsuleHalfHeight() end) or 100
    local world = UEH.GetWorld()
    local loc = pawn:K2_GetActorLocation()
    S.cam = world:SpawnActor(StaticFindObject("/Script/Engine.CameraActor"), { X = loc.X, Y = loc.Y, Z = loc.Z + 50 }, { Pitch = 0, Yaw = 0, Roll = 0 })
    if not (S.cam and S.cam:IsValid()) then log("could not spawn camera") S.running = false return end
    try("cam setup", function() S.cam.CameraComponent.bConstrainAspectRatio = false end)
    pc:SetViewTargetWithBlend(S.cam, 0.0, 0, 0.0, false)

    try("input lock", function() pc:SetIgnoreMoveInput(true); pc:SetIgnoreLookInput(true); S.lockedInput = true end)
    if CFG.hide_hud then
        try("hud hide", function()
            local hud = FindFirstOf("UI_HUD_C")
            if hud and hud:IsValid() then S.hud = hud; S.hudPrev = hud:GetVisibility(); hud:SetVisibility(1) end
        end)
    end
    if CFG.pause_autosave then
        try("pause save", function()
            local gs = StaticFindObject("/Script/Maine.Default__SurvivalGameplayStatics")
            S.slm = gs:GetSaveLoadManager(UEH.GetWorldContextObject())
            S.slm:PauseSave(); S.pausedSave = true
        end)
    end
    if CFG.invulnerable then
        try("invulnerable", function() S.damagePrev = pawn.bCanBeDamaged; pawn.bCanBeDamaged = false end)
    end
    log("FPV started (hud=%s save=%s damagePrev=%s). F8 stop, F9 re-zero, F10 emergency restore.",
        tostring(S.hud ~= nil), tostring(S.pausedSave), tostring(S.damagePrev))

    local runId = S
    LoopAsync(8, function()
        if S ~= runId or not S.running then return true end
        if not S.busy then
            S.busy = true
            ExecuteInGameThread(function()
                local ok, e = pcall(step)
                if not ok then log("step error: %s", tostring(e)); stop("error") end
                S.busy = false
            end)
        end
        return false
    end)
    LoopAsync(1000, function()
        if S ~= runId or not S.running then return true end
        touchFlag()
        return false
    end)
end

-- ---------- launcher interface: command.txt in, status.txt out (all in the bridge folder) ----------
local CMD    = DIR .. "command.txt"
local STATUS = DIR .. "status.txt"
local function writeStatus(world)
    local f = io.open(STATUS, "w")
    if f then
        f:write(string.format("running=%d\nworld=%d\nfaded=%d\ntime=%d\n", S.running and 1 or 0, world and 1 or 0, (S.faded and 1) or 0, os.time()))
        f:close()
    end
end
LoopAsync(500, function()
    local f = io.open(CMD, "r")
    if f then
        local c = f:read("*l"); f:close(); os.remove(CMD)
        if c == "start" then ExecuteInGameThread(function() try("start", start) end)
        elseif c == "stop" then ExecuteInGameThread(function() stop("launcher") end)
        elseif c == "rezero" and S.running then S.rezero = true end
    end
    return false
end)
local worldPc = nil
NotifyOnNewObject("/Script/Engine.PlayerController", function(pc) worldPc = pc end)
LoopAsync(1000, function()
    if S.running then writeStatus(true)
    else
        local ok, world = pcall(function() return worldPc ~= nil and worldPc:IsValid() and worldPc.Pawn ~= nil and worldPc.Pawn:IsValid() end)
        writeStatus(ok and world)
    end
    return false
end)

RegisterKeyBind(Key.F8, function()
    ExecuteInGameThread(function()
        if S.running then stop("F8") else try("start", start) end
    end)
end)
RegisterKeyBind(Key.F9, function() if S.running then S.rezero = true; log("re-zero requested") end end)
RegisterKeyBind(Key.F10, function() ExecuteInGameThread(function() stop("F10") end) end)

-- a new world (loading a save, going to the menu) invalidates our objects: stop cleanly
NotifyOnNewObject("/Script/Engine.PlayerController", function()
    if S.running then ExecuteInGameThread(function() S.running = false; os.remove(FLAG); log("world changed; bridge reset") end) end
end)

log("BridgeMod loaded. F8 = start/stop FPV (needs Liftoff in Free Flight with the BridgeProbe plugin).")
