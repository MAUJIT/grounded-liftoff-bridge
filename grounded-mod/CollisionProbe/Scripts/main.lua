-- Read-only research probe. F7 = census of collision near the player (what a drone would have to collide with).
-- Writes only to the UE4SS log. Takes a few seconds; the game may hitch.
local UEH = require("UEHelpers")
local R = 3000 -- cm around the player
local function P(fmt, ...) print(string.format("[ColProbe] " .. fmt .. "\n", ...)) end
local function num(v)
    if type(v) == "number" then return v end
    local ok, r = pcall(function() return v:get() end)
    if ok and type(r) == "number" then return r end
    return tonumber(tostring(v)) or 0
end
local function try(label, f)
    local ok, r = pcall(f)
    if not ok then P("%s: ERROR %s", label, tostring(r)) end
    return ok and r or nil
end

local function census()
    local pc = UEH.GetPlayerController()
    local pawn = pc.Pawn
    local c = pawn:K2_GetActorLocation()
    P("=== begin: centre (%.0f,%.0f,%.0f) radius %d cm ===", c.X, c.Y, c.Z, R)
    local t0 = os.clock()
    local comps = FindAllOf("StaticMeshComponent") or {}
    P("StaticMeshComponent-family objects total: %d (%.1fs)", #comps, os.clock() - t0)

    local byClass, byMesh, shown = {}, {}, 0
    local near = 0
    for _, comp in ipairs(comps) do
        local okb, b = pcall(function() return comp.Bounds end)
        if okb and b then
            local o, rad = b.Origin, num(b.SphereRadius)
            local dx, dy, dz = num(o.X) - c.X, num(o.Y) - c.Y, num(o.Z) - c.Z
            if dx * dx + dy * dy + dz * dz <= (R + rad) * (R + rad) then
                near = near + 1
                local cls = comp:GetClass():GetFName():ToString()
                local ce = try("collision enabled", function() return comp:GetCollisionEnabled() end) or -1
                local resp = try("pawn response", function() return comp:GetCollisionResponseToChannel(3) end) or -1 -- ECC_Pawn=3
                local key = string.format("%s ce=%s pawnResp=%s", cls, tostring(ce), tostring(resp))
                local e = byClass[key] or { n = 0, inst = 0 }
                e.n = e.n + 1
                local isIsm = cls:find("Instanced") ~= nil
                if isIsm then e.inst = e.inst + (try("inst count", function() return comp:GetInstanceCount() end) or 0) end
                byClass[key] = e
                if isIsm and ce ~= 0 and shown < 12 then
                    shown = shown + 1
                    local sm = try("mesh", function() return comp.StaticMesh end)
                    local nm = (sm and sm:IsValid()) and sm:GetFName():ToString() or "nil"
                    local inside = try("overlap sphere", function() return comp:GetInstancesOverlappingSphere(c, R, true, {}) end)
                    local ntype = type(inside)
                    local ncount = (ntype == "table") and #inside or -1
                    local shapes = try("shapes", function()
                        local ag = sm.BodySetup.AggGeom
                        return string.format("box=%d sphere=%d sphyl=%d convex=%d traceFlag=%s", #ag.BoxElems, #ag.SphereElems, #ag.SphylElems, #ag.ConvexElems, tostring(sm.BodySetup.CollisionTraceFlag))
                    end) or "?"
                    P("  ISM '%s' mesh=%s inst=%s inRadius(%s)=%s  %s  profile=%s", comp:GetFName():ToString(), nm,
                        tostring(try("ic", function() return comp:GetInstanceCount() end)), ntype, tostring(ncount), shapes,
                        tostring(try("profile", function() return comp:GetCollisionProfileName():ToString() end)))
                end
            end
        end
    end
    P("components whose bounds touch the sphere: %d", near)
    local rows = {}
    for k, e in pairs(byClass) do rows[#rows + 1] = { k = k, n = e.n, inst = e.inst } end
    table.sort(rows, function(a, b) return a.n > b.n end)
    for i = 1, math.min(#rows, 25) do P("  %-95s components=%d instances=%d", rows[i].k, rows[i].n, rows[i].inst) end

    try("landscape", function()
        local ls = FindAllOf("Landscape") or {}
        local lc = FindAllOf("LandscapeComponent") or {}
        P("Landscape actors=%d components=%d", #ls, #lc)
    end)
    try("overlap api", function()
        local ksl = StaticFindObject("/Script/Engine.Default__KismetSystemLibrary")
        local out = {}
        local r1, r2 = ksl:SphereOverlapComponents(UEH.GetWorldContextObject(), c, R, { 1, 2, 3, 4, 5, 6 }, nil, {}, out)
        P("SphereOverlapComponents returned %s / %s ; out table size=%d", tostring(r1), tostring(r2), #out)
    end)
    P("=== end (%.1fs) ===", os.clock() - t0)
end

RegisterKeyBind(Key.F7, function() ExecuteInGameThread(function() try("census", census) end) end)
P("CollisionProbe loaded; F7 runs the census near the player.")
