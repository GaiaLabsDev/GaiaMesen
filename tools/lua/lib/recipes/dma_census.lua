-- description: Log every DMA (and HDMA setup) while the game runs and say what it moves: BG tiles (with bpp) or tilemap, sprite tiles, mode 7 map or tiles, palette, OAM, WRAM. Sources are given as ROM offsets where they are in ROM.
-- includes: mesen_kit
-- frames: 600
-- writes: none
-- args: maxEvents (default 400, distinct transfers kept), sample (default 16, source bytes kept per transfer), vramOnly (default false)
--
-- A transfer is classified twice: with the PPU registers when it starts, and with the registers at the end of that
-- frame (games often load VRAM in forced blank before they point a BG at it). "class" is the end-of-frame reading
-- when the two differ and the end-of-frame one is not "unused". Repeated transfers (same source, destination, size)
-- are counted, not listed again.
local maxEvents = args.maxEvents or 400
local sampleLen = args.sample or 16
local vramOnly = args.vramOnly or false

local mt = emu.memType
local peekType = mt.snesDebug or mt.snesMemory
local events, order, pending = {}, {}, {}
local total, hdmaSetups = 0, {}

local function get(st, key, default)
  local v = st[key]
  if v == nil then return default end
  return v
end

-- bits per pixel of BG layer n (0-3) in mode m, 0 = no such layer
local BPP = {
  [0] = { 2, 2, 2, 2 }, [1] = { 4, 4, 2, 0 }, [2] = { 4, 4, 0, 0 }, [3] = { 8, 4, 0, 0 },
  [4] = { 8, 2, 0, 0 }, [5] = { 4, 2, 0, 0 }, [6] = { 4, 0, 0, 0 }, [7] = { 8, 0, 0, 0 },
}

-- What the VRAM word range [lo, hi] is for, with the PPU state st. Returns class, detail, others: when more than one
-- use matches (sprite tiles at the same place as BG tiles, say) the first in the order tilemap, BG tiles, sprite
-- tiles wins and the rest are listed in others ("class: detail" strings).
local function classifyVram(st, lo, hi, port)
  local mode = get(st, "ppu.bgMode", 0)
  local function overlaps(a, b) return lo < b and hi >= a end
  if mode == 7 then
    if port == 0x18 then return "mode7Tilemap", "BG1 mode 7 map (low bytes)" end
    if port == 0x19 then return "mode7Tiles", "BG1 mode 7 tiles, 8bpp (high bytes)" end
    if overlaps(0, 0x4000) then return "mode7MapAndTiles", "BG1 mode 7 map and tiles (interleaved)" end
  end
  local found = {}
  for i = 0, 3 do
    local bpp = BPP[mode][i + 1]
    if bpp > 0 then
      local base = get(st, "ppu.layers[" .. i .. "].tilemapAddress", 0)
      local size = 0x400
      if get(st, "ppu.layers[" .. i .. "].doubleWidth", false) then size = size * 2 end
      if get(st, "ppu.layers[" .. i .. "].doubleHeight", false) then size = size * 2 end
      if overlaps(base, base + size) then
        found[#found + 1] = { "tilemap", string.format("BG%d tilemap (mode %d)", i + 1, mode) }
      end
    end
  end
  local best, bestBase = nil, -1
  for i = 0, 3 do
    local bpp = BPP[mode][i + 1]
    if bpp > 0 then
      local base = get(st, "ppu.layers[" .. i .. "].chrAddress", 0)
      local size = 1024 * bpp * 4 -- 1024 tiles of 8x8, in words
      if overlaps(base, base + size) and base > bestBase then
        best, bestBase = string.format("BG%d tiles, %dbpp (mode %d)", i + 1, bpp, mode), base
      end
    end
  end
  if best then found[#found + 1] = { "bgTiles", best } end
  local objBase = get(st, "ppu.oamBaseAddress", 0)
  local objGap = get(st, "ppu.oamAddressOffset", 0)
  if overlaps(objBase, objBase + 0x1000) or overlaps(objBase + 0x1000 + objGap, objBase + 0x2000 + objGap) then
    found[#found + 1] = { "spriteTiles", "sprite tiles, 4bpp" }
  end
  if #found == 0 then return "unused", string.format("no BG or sprite of mode %d points here", mode) end
  local others = nil
  for k = 2, #found do
    others = others or {}
    others[#others + 1] = found[k][1] .. ": " .. found[k][2]
  end
  return found[1][1], found[1][2], others
end

local function sourceInfo(bank, addr)
  local cpuAddr = (bank << 16) | addr
  local info = { cpu = string.format("%02X:%04X", bank, addr) }
  local ok, abs = pcall(emu.convertAddress, cpuAddr, mt.snesMemory)
  if ok and abs then
    if abs.memType == mt.snesPrgRom then
      info.prgOffset = abs.address
    elseif abs.memType == mt.snesWorkRam then
      info.wram = abs.address
    elseif abs.memType == mt.snesSaveRam then
      info.saveRam = abs.address
    end
  end
  return info
end

-- For a tilemap: share of entries whose tile number is the previous one + 1 (a linear, bitmap-like layout).
local function linearShare(cpuAddr, size)
  local n = math.min(size // 2, 512)
  if n < 4 then return nil end
  local seq, prev = 0, nil
  for i = 0, n - 1 do
    local lo = emu.read(cpuAddr + i * 2, peekType)
    local hi = emu.read(cpuAddr + i * 2 + 1, peekType)
    local tile = ((hi & 0x03) << 8) | lo
    if prev ~= nil and tile == prev + 1 then seq = seq + 1 end
    prev = tile
  end
  return seq / (n - 1)
end

local function record(channel, st, frame)
  local p = "dmaController.channel[" .. channel .. "]."
  local port = get(st, p .. "destAddress", 0)
  local toCpu = get(st, p .. "invertDirection", false)
  local bank, addr = get(st, p .. "srcBank", 0), get(st, p .. "srcAddress", 0)
  local size = get(st, p .. "transferSize", 0)
  if size == 0 then size = 0x10000 end
  local tmode = get(st, p .. "transferMode", 0)
  local fixed = get(st, p .. "fixedTransfer", false)
  local isVram = port == 0x18 or port == 0x19
  if vramOnly and not isVram then return end

  local key = string.format("%02X%04X:%02X:%d:%d", bank, addr, port, size, toCpu and 1 or 0)
  local ev = events[key]
  if ev then
    ev.count = ev.count + 1
    ev.lastFrame = frame
  else
    if #order >= maxEvents then return end
    ev = {
      count = 1, firstFrame = frame, lastFrame = frame, channel = channel, size = size,
      source = sourceInfo(bank, addr), fixedSource = fixed, transferMode = tmode,
      direction = toCpu and "ppuToCpu" or "cpuToPpu", port = string.format("$21%02X", port),
    }
    if isVram then
      local word = get(st, "ppu.vramAddress", 0)
      local words = tmode == 1 and size // 2 or size
      ev.vramWord = string.format("%04X", word)
      ev.vramWords = words
      ev.vramByte = string.format("%04X", (word * 2) & 0xFFFF)
      local cls, detail, others = classifyVram(st, word, word + words - 1, tmode == 1 and 0 or port)
      ev.classAtStart, ev.detailAtStart, ev.alsoMatches = cls, detail, others
      ev.class, ev.detail = cls, detail
      ev.lo, ev.hi, ev.mport = word, word + words - 1, tmode == 1 and 0 or port
      pending[#pending + 1] = ev
      if not toCpu and not fixed then
        ev.linearTilemapShare = nil
        if cls == "tilemap" then ev.linearTilemapShare = linearShare((bank << 16) | addr, size) end
      end
    elseif port == 0x22 then
      ev.class, ev.detail = "palette", string.format("CGRAM from color %d", get(st, "ppu.cgramAddress", 0))
    elseif port == 0x04 then
      ev.class, ev.detail = "oam", "sprite table (OAM)"
    elseif port == 0x80 then
      ev.class, ev.detail = "wram", "WRAM through $2180"
    else
      ev.class, ev.detail = "register", string.format("PPU register $21%02X", port)
    end
    if not toCpu and not fixed and sampleLen > 0 then
      local bytes = {}
      for i = 0, math.min(sampleLen, size) - 1 do bytes[#bytes + 1] = string.format("%02X", emu.read(((bank << 16) | addr) + i, peekType)) end
      ev.sample = table.concat(bytes, " ")
    end
    events[key] = ev
    order[#order + 1] = ev
  end
end

emu.addMemoryCallback(function(address, value)
  local st = emu.getState()
  local frame = get(st, "ppu.frameCount", 0)
  for ch = 0, 7 do
    if (value >> ch) & 1 == 1 then
      total = total + 1
      record(ch, st, frame)
    end
  end
end, emu.callbackType.write, 0x420B)

emu.addMemoryCallback(function(address, value)
  if value == 0 then return end
  local st = emu.getState()
  for ch = 0, 7 do
    if (value >> ch) & 1 == 1 then
      local p = "dmaController.channel[" .. ch .. "]."
      local key = string.format("%d:%02X", ch, get(st, p .. "destAddress", 0))
      if not hdmaSetups[key] then
        local bank, addr = get(st, p .. "srcBank", 0), get(st, p .. "srcAddress", 0)
        hdmaSetups[key] = { channel = ch, port = string.format("$21%02X", get(st, p .. "destAddress", 0)),
          table = sourceInfo(bank, addr), indirect = get(st, p .. "hdmaIndirectAddressing", false), mode = get(st, p .. "transferMode", 0) }
      end
    end
  end
end, emu.callbackType.write, 0x420C)

emu.addEventCallback(function()
  local st = emu.getState()
  for _, ev in ipairs(pending) do
    local cls, detail, others = classifyVram(st, ev.lo, ev.hi, ev.mport)
    if cls ~= ev.classAtStart and cls ~= "unused" then ev.class, ev.detail, ev.alsoMatches = cls, detail, others end
    ev.lo, ev.hi, ev.mport = nil, nil, nil
  end
  pending = {}
  local byClass = {}
  for _, ev in ipairs(order) do byClass[ev.class] = (byClass[ev.class] or 0) + ev.count end
  local hdma = {}
  for _, h in pairs(hdmaSetups) do hdma[#hdma + 1] = h end
  emu.mcp.result({ transfers = total, distinct = #order, truncated = #order >= maxEvents, byClass = byClass, events = order, hdma = hdma })
end, emu.eventType.endFrame)
