-- Read-only research probe. F7 = what is near the player (overlap query). F6 = terrain height line-trace test.
-- Writes only to the UE4SS log.
local UEH = require("UEHelpers")
local function P(fmt, ...) print(string.format("[ColProbe] " .. fmt .. "\n", ...)) end
local function try(label, f)
    local ok, r = pcall(f)
    if not ok then P("%s: ERROR %s", label, tostring(r)) end
    return ok and r or nil
end
local function num(v)
    if type(v) == "number" then return v end
    local ok, r = pcall(function() return v:get() end)
    if ok and type(r) == "number" then return r end
    return tonumber(tostring(v)) or 0
end
local function un(x)
    local ok, r = pcall(function() return x:get() end)
    if ok and r ~= nil then return r end
    return x
end
local function name(o) if o and o:IsValid() then return o:GetFName():ToString() end return "nil" end
local ksl = nil
local function K() if not (ksl and ksl:IsValid()) then ksl = StaticFindObject("/Script/Engine.Default__KismetSystemLibrary") end return ksl end

local function census(R)
    local pc = UEH.GetPlayerController()
    local c = pc.Pawn:K2_GetActorLocation()
    P("=== F7 overlap census: centre (%.0f,%.0f,%.0f) radius %d cm ===", c.X, c.Y, c.Z, R)
    local t0 = os.clock()
    local out = {}
    local types = {}
    for i = 1, 16 do types[i] = i - 1 end -- ObjectTypeQuery1..: EObjectTypeQuery values start at 0
    local ok = K():SphereOverlapComponents(UEH.GetWorldContextObject(), c, R, types, nil, {}, out)
    P("query ok=%s, %d components (%.2fs)", tostring(ok), #out, os.clock() - t0)
    local byKey, order = {}, {}
    for i, comp in ipairs(out) do
        local v = un(comp)
        if v and v:IsValid() then
            local cls = v:GetClass():GetFName():ToString()
            local owner = try("owner", function() return v:GetOwner():GetClass():GetFName():ToString() end) or "?"
            local ce = try("ce", function() return v:GetCollisionEnabled() end) or -1
            local pawn = try("pawn", function() return v:GetCollisionResponseToChannel(3) end) or -1
            local prof = try("prof", function() return v:GetCollisionProfileName():ToString() end) or "?"
            local mesh = "-"
            local inst = 0
            local shapes = "-"
            local sm = try("mesh", function() return v.StaticMesh end)
            if sm and sm:IsValid() then
                mesh = sm:GetFName():ToString()
                shapes = try("shapes", function()
                    local ag = sm.BodySetup.AggGeom
                    return string.format("box=%d sph=%d sphyl=%d convex=%d trace=%s", #ag.BoxElems, #ag.SphereElems, #ag.SphylElems, #ag.ConvexElems, tostring(sm.BodySetup.CollisionTraceFlag))
                end) or "?"
            end
            if cls:find("Instanced") then inst = try("inst", function() return v:GetInstanceCount() end) or 0 end
            local key = string.format("%s owner=%s ce=%s pawnResp=%s profile=%s mesh=%s %s", cls, owner, tostring(ce), tostring(pawn), prof, mesh, shapes)
            if not byKey[key] then byKey[key] = { n = 0, inst = 0 }; order[#order + 1] = key end
            byKey[key].n = byKey[key].n + 1
            byKey[key].inst = byKey[key].inst + inst
        end
    end
    table.sort(order, function(a, b) return byKey[a].n > byKey[b].n end)
    for i = 1, math.min(#order, 40) do P("  x%d inst=%d  %s", byKey[order[i]].n, byKey[order[i]].inst, order[i]) end
    P("=== end (%.2fs) ===", os.clock() - t0)
end

local function terrain()
    local pc = UEH.GetPlayerController()
    local c = pc.Pawn:K2_GetActorLocation()
    P("=== F6 terrain trace test at (%.0f,%.0f) ===", c.X, c.Y)
    local wc = UEH.GetWorldContextObject()
    local N, step = 20, 100 -- 20x20 grid, 100 cm
    local t0 = os.clock()
    local hits, minz, maxz, firstLog = 0, 1e9, -1e9, true
    local cls = {}
    for ix = 0, N - 1 do
        for iy = 0, N - 1 do
            local x, y = c.X + (ix - N / 2) * step, c.Y + (iy - N / 2) * step
            local hit = {}
            local ok = K():LineTraceSingle(wc, { X = x, Y = y, Z = c.Z + 3000 }, { X = x, Y = y, Z = c.Z - 3000 }, 0, false, {}, 0, hit, true,
                { R = 1, G = 0, B = 0, A = 1 }, { R = 0, G = 1, B = 0, A = 1 }, 0)
            if firstLog then
                firstLog = false
                P("first trace: ok=%s hit type=%s", tostring(ok), type(hit))
                try("hit fields", function()
                    P("  ImpactPoint.Z=%s Component=%s Actor=%s", tostring(num(hit.ImpactPoint.Z)), name(un(hit.Component)), name(un(hit.Actor)))
                end)
            end
            if ok then
                hits = hits + 1
                local z = try("z", function() return num(hit.ImpactPoint.Z) end) or 0
                if z < minz then minz = z end
                if z > maxz then maxz = z end
                local cn = try("comp", function() return un(hit.Component):GetClass():GetFName():ToString() end) or "?"
                cls[cn] = (cls[cn] or 0) + 1
            end
        end
    end
    P("%d traces in %.3fs, hits=%d, z range %.0f..%.0f (relief %.0f cm)", N * N, os.clock() - t0, hits, minz, maxz, maxz - minz)
    for k, v in pairs(cls) do P("  hit class %s x%d", k, v) end
    P("=== end ===")
end

RegisterKeyBind(Key.F7, function() ExecuteInGameThread(function() try("census", function() census(3000) end) end) end)
RegisterKeyBind(Key.F6, function() ExecuteInGameThread(function() try("terrain", terrain) end) end)
P("CollisionProbe loaded. F7 = overlap census (30 m), F6 = terrain trace test.")
