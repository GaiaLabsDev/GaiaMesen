#pragma once
#include "pch.h"
#include "Utilities/SimpleLock.h"

//Playthrough mapping: what a run shows about a game that the code/data log does not keep.
//Indirect jumps and calls (which pointer table they read, every target they reached), DMA and HDMA setups as they
//start (drained by the UI once per frame, which classifies them against the PPU state), and instructions that real
//code rarely runs (BRK, STP, WDM) as a sign that the CPU went astray. Offsets only: nothing here holds ROM bytes.

struct MappingIndirectJump
{
	int32_t SiteOffset; //ROM offset of the jump instruction (-1 when it is not in ROM)
	uint32_t SiteCpu;
	int32_t TableOffset; //ROM offset of the pointer that was read (-1 when it is not in ROM)
	uint32_t TableCpu;
	int32_t TargetOffset; //ROM offset of the target (-1 when it is not in ROM)
	uint32_t TargetCpu;
	uint32_t Count;
	uint8_t OpCode;
	uint8_t TargetFlags; //M8/X8 (CdlFlags values) at the target
	uint8_t Reserved[2];
};

enum class MappingDmaFlags : uint8_t
{
	None = 0,
	ToCpu = 1,
	Fixed = 2,
	Hdma = 4,
	HdmaIndirect = 8,
};

struct MappingDmaEvent
{
	uint32_t Frame;
	int32_t SourceOffset; //ROM offset of the source (-1 when it is not in ROM)
	int32_t SourceWram; //WRAM offset of the source (-1 when it is not in WRAM)
	uint32_t SourceCpu;
	uint32_t Size;
	uint16_t VramAddress; //VRAM word address when the transfer started
	uint8_t Channel;
	uint8_t Port; //B-bus register ($21xx low byte)
	uint8_t TransferMode;
	uint8_t Flags; //MappingDmaFlags
	uint8_t CgramAddress;
	uint8_t Reserved;
};

struct MappingSuspect
{
	int32_t Offset; //ROM offset of the instruction
	uint32_t Cpu;
	uint32_t Count;
	uint8_t OpCode;
	uint8_t Reserved[3];
};

class MappingLog
{
private:
	static constexpr size_t MaxIndirectJumps = 32768;
	static constexpr size_t MaxSuspects = 4096;
	static constexpr size_t MaxPendingDma = 8192;

	SimpleLock _lock;
	bool _enabled = false;
	unordered_map<uint64_t, MappingIndirectJump> _jumps;
	unordered_map<int64_t, MappingSuspect> _suspects;
	vector<MappingDmaEvent> _dma;
	uint32_t _droppedDma = 0;
	vector<uint32_t> _newBytes; //ROM offsets first logged as code (or data, with bit 31 set) since the last drain
	uint32_t _droppedNewBytes = 0;

public:
	bool IsEnabled() { return _enabled; }

	void SetEnabled(bool enabled)
	{
		auto lock = _lock.AcquireSafe();
		_enabled = enabled;
	}

	void Clear()
	{
		auto lock = _lock.AcquireSafe();
		_jumps.clear();
		_suspects.clear();
		_dma.clear();
		_droppedDma = 0;
		_newBytes.clear();
		_droppedNewBytes = 0;
	}

	//Called when a ROM byte gets its first code or data flag in the code/data log, so the UI knows the frame it was first seen in
	__forceinline void AddNewByte(uint32_t offset, bool isData)
	{
		auto lock = _lock.AcquireSafe();
		if(_newBytes.size() >= 0x1000000) {
			_droppedNewBytes++;
			return;
		}
		_newBytes.push_back(isData ? (offset | 0x80000000) : offset);
	}

	uint32_t TakeNewBytes(uint32_t* output, uint32_t maxCount, uint32_t& dropped)
	{
		auto lock = _lock.AcquireSafe();
		uint32_t count = (uint32_t)std::min<size_t>(maxCount, _newBytes.size());
		memcpy(output, _newBytes.data(), count * sizeof(uint32_t));
		_newBytes.erase(_newBytes.begin(), _newBytes.begin() + count);
		dropped = _droppedNewBytes;
		_droppedNewBytes = 0;
		return count;
	}

	void AddIndirectJump(uint8_t opCode, int32_t siteOffset, uint32_t siteCpu, int32_t tableOffset, uint32_t tableCpu, int32_t targetOffset, uint32_t targetCpu, uint8_t targetFlags)
	{
		uint64_t key = ((uint64_t)siteCpu << 32) | targetCpu;
		auto lock = _lock.AcquireSafe();
		auto result = _jumps.find(key);
		if(result != _jumps.end()) {
			result->second.Count++;
			result->second.TargetFlags |= targetFlags;
			return;
		}
		if(_jumps.size() >= MaxIndirectJumps) {
			return;
		}
		MappingIndirectJump jump = {};
		jump.SiteOffset = siteOffset;
		jump.SiteCpu = siteCpu;
		jump.TableOffset = tableOffset;
		jump.TableCpu = tableCpu;
		jump.TargetOffset = targetOffset;
		jump.TargetCpu = targetCpu;
		jump.Count = 1;
		jump.OpCode = opCode;
		jump.TargetFlags = targetFlags;
		_jumps[key] = jump;
	}

	void AddSuspect(uint8_t opCode, int32_t offset, uint32_t cpu)
	{
		auto lock = _lock.AcquireSafe();
		auto result = _suspects.find(offset);
		if(result != _suspects.end()) {
			result->second.Count++;
			return;
		}
		if(_suspects.size() >= MaxSuspects) {
			return;
		}
		MappingSuspect suspect = {};
		suspect.Offset = offset;
		suspect.Cpu = cpu;
		suspect.Count = 1;
		suspect.OpCode = opCode;
		_suspects[offset] = suspect;
	}

	void AddDma(const MappingDmaEvent& evt)
	{
		auto lock = _lock.AcquireSafe();
		if(_dma.size() >= MaxPendingDma) {
			_droppedDma++;
			return;
		}
		_dma.push_back(evt);
	}

	uint32_t GetIndirectJumps(MappingIndirectJump* output, uint32_t maxCount)
	{
		auto lock = _lock.AcquireSafe();
		uint32_t count = 0;
		for(auto& entry : _jumps) {
			if(count >= maxCount) {
				break;
			}
			output[count++] = entry.second;
		}
		return count;
	}

	uint32_t GetSuspects(MappingSuspect* output, uint32_t maxCount)
	{
		auto lock = _lock.AcquireSafe();
		uint32_t count = 0;
		for(auto& entry : _suspects) {
			if(count >= maxCount) {
				break;
			}
			output[count++] = entry.second;
		}
		return count;
	}

	//Moves up to maxCount pending DMA events to output (oldest first); dropped = events lost because the queue was full.
	uint32_t TakeDmaEvents(MappingDmaEvent* output, uint32_t maxCount, uint32_t& dropped)
	{
		auto lock = _lock.AcquireSafe();
		uint32_t count = (uint32_t)std::min<size_t>(maxCount, _dma.size());
		for(uint32_t i = 0; i < count; i++) {
			output[i] = _dma[i];
		}
		_dma.erase(_dma.begin(), _dma.begin() + count);
		dropped = _droppedDma;
		_droppedDma = 0;
		return count;
	}
};
