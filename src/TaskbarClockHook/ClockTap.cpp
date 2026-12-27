// 任务栏时钟文本接管：在 explorer 进程内实现两套路径。
//   Windows 11：优先直写原生 XAML 时钟，全部自定义时可回退到系统格式化钩子；
//   Windows 10：子类化 TrayClockWClass，在 WM_PAINT 中按同一份共享内存自绘多行。
//
// 关键点（来自对 Windows 11 26300 的实测）：
//   - 可见的时钟文本由 SystemTray.dll 调用 GetTimeFormatEx(fmt=nullptr, flags=0x2/0x6)
//     和 GetDateFormatEx(fmt=nullptr, flags=0x41) 生成，调用者是 SystemTray.dll。
//   - 全部显示器自定义且直写不可用时替换这两个调用的返回值；按屏设置通过原生 XAML 时钟文本和可见性实现，
//     关闭或退出时撤销属性回调并恢复文本、绑定和可见性，不创建额外窗口或元素。
//   - 转发入口传递原始调用地址，用模块归属识别 SystemTray.dll，不依赖具体函数偏移。
#include <windows.h>
#include <psapi.h>
#include <intrin.h>
#include <stdio.h>
#include <stdlib.h>
#include <memory>
#include <string>
#include <vector>
#include <dbghelp.h>
#include <unknwn.h>
#undef GetCurrentTime
#include <winrt/Windows.UI.h>
#include <winrt/Windows.UI.Xaml.h>
#include <winrt/Windows.UI.Xaml.Controls.h>
#include <winrt/Windows.UI.Xaml.Data.h>
#include <winrt/Windows.UI.Xaml.Media.h>
#include "ClockXamlPolicy.h"
#pragma comment(lib, "windowsapp.lib")
#pragma comment(lib, "dbghelp.lib")

#define CLOCKTAP_MAX_PATCHES 512
#define CLOCKTAP_MAX_CLOCKS 8
#define CLOCKTAP_MAX_TRAY_WINDOWS 96
#define CLOCKTAP_CLOCK_TIMER 0xCC01
// 安装/卸载交给时钟窗口自身处理：SetTimer、KillTimer 与恢复窗口过程都必须在窗口所属线程执行，
// 从注入线程直接调用只会把 WM_TIMER 投递到注入线程的队列，时钟永远不会刷新。
#define CLOCKTAP_MSG_INSTALL (WM_APP + 0x51)
#define CLOCKTAP_MSG_UNINSTALL (WM_APP + 0x52)
#define CLOCKTAP_MSG_TRAY_UNINSTALL (WM_APP + 0x53)
#define CLOCKTAP_WINDOWS11_BUILD 22000

namespace
{
	typedef int (WINAPI* PFN_GET_TIME_FORMAT_EX)(LPCWSTR, DWORD, const SYSTEMTIME*, LPCWSTR, LPWSTR, int);
	typedef int (WINAPI* PFN_GET_DATE_FORMAT_EX)(LPCWSTR, DWORD, const SYSTEMTIME*, LPCWSTR, LPWSTR, int, LPCWSTR);

	struct IatPatch
	{
		ULONG_PTR* slot;
		ULONG_PTR original;
	};

	// 独立的 x64 入口跳板在卸载后继续转发到系统函数，容纳已经读到旧入口的线程。
	struct CallbackRelay
	{
		void* target;
		volatile LONG active;
		RUNTIME_FUNCTION unwind;
		BYTE unwindInfo[8];
		BYTE* entry;
		CallbackRelay* next;
	};

	CallbackRelay* g_relays;

	CallbackRelay* CreateRelay(void* callback, int argumentCount, bool forwardCaller = false)
	{
		BYTE* allocation = static_cast<BYTE*>(VirtualAlloc(nullptr, 8192, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE));
		if (!allocation)
			return nullptr;
		CallbackRelay* relay = reinterpret_cast<CallbackRelay*>(allocation + 4096);
		relay->target = callback;
		relay->entry = allocation;
		BYTE* code = allocation;
		// x64 ABI：72 字节栈帧，包含 shadow space、栈参数并保持 16 字节对齐。
		const BYTE prologue[] = { 0x48, 0x83, 0xEC, 0x48, 0x49, 0xBB };
		memcpy(code, prologue, sizeof(prologue));
		code += sizeof(prologue);
		memcpy(code, &relay, sizeof(relay));
		code += sizeof(relay);
		const BYTE increment[] = { 0xF0, 0x41, 0xFF, 0x43, 0x08 };
		memcpy(code, increment, sizeof(increment));
		code += sizeof(increment);
		for (int index = 4; index < argumentCount; ++index)
		{
			const BYTE load[] = { 0x48, 0x8B, 0x84, 0x24 };
			memcpy(code, load, sizeof(load));
			code += sizeof(load);
			DWORD offset = 0x48 + 8 + index * 8;
			memcpy(code, &offset, sizeof(offset));
			code += sizeof(offset);
			const BYTE store[] = { 0x48, 0x89, 0x44, 0x24, static_cast<BYTE>(index * 8) };
			memcpy(code, store, sizeof(store));
			code += sizeof(store);
		}
		// 原始返回地址位于转发入口的栈帧之上，作为额外参数传给格式化钩子。
		// RtlCaptureStackBackTrace 在部分系统上会停止于动态代码，不能据此识别调用方。
		if (forwardCaller)
		{
			const BYTE caller[] = { 0x48, 0x8B, 0x44, 0x24, 0x48,
				0x48, 0x89, 0x44, 0x24, static_cast<BYTE>(argumentCount * 8) };
			memcpy(code, caller, sizeof(caller));
			code += sizeof(caller);
		}
		const BYTE call[] = { 0x41, 0xFF, 0x13, 0x49, 0xBB };
		memcpy(code, call, sizeof(call));
		code += sizeof(call);
		memcpy(code, &relay, sizeof(relay));
		code += sizeof(relay);
		const BYTE epilogue[] = { 0xF0, 0x41, 0xFF, 0x4B, 0x08, 0x48, 0x83, 0xC4, 0x48, 0xC3 };
		memcpy(code, epilogue, sizeof(epilogue));
		code += sizeof(epilogue);
		const BYTE unwind[] = { 1, 4, 1, 0, 4, 0x82, 0, 0 }; // UWOP_ALLOC_SMALL，72 字节
		memcpy(relay->unwindInfo, unwind, sizeof(unwind));
		relay->unwind.BeginAddress = 0;
		relay->unwind.EndAddress = static_cast<DWORD>(code - allocation);
		relay->unwind.UnwindData = static_cast<DWORD>(reinterpret_cast<BYTE*>(relay->unwindInfo) - allocation);
		// 供撤销后的临时消息钩子安全返回零。
		allocation[256] = 0x31;
		allocation[257] = 0xC0;
		allocation[258] = 0xC3;
		DWORD protect = 0;
		if (!VirtualProtect(allocation, 4096, PAGE_EXECUTE_READ, &protect))
		{
			VirtualFree(allocation, 0, MEM_RELEASE);
			return nullptr;
		}
		FlushInstructionCache(GetCurrentProcess(), allocation, 4096);
		if (!RtlAddFunctionTable(&relay->unwind, 1, reinterpret_cast<DWORD64>(allocation)))
		{
			VirtualFree(allocation, 0, MEM_RELEASE);
			return nullptr;
		}

		relay->next = g_relays;
		g_relays = relay;

		return relay;
	}

	CallbackRelay* g_timeRelay;
	CallbackRelay* g_dateRelay;
	volatile LONG g_stop;
	HMODULE g_module;
	ClockTapShared* g_shared;
	PFN_GET_TIME_FORMAT_EX g_timeFormat;
	PFN_GET_DATE_FORMAT_EX g_dateFormat;
	IatPatch g_patches[CLOCKTAP_MAX_PATCHES];
	volatile LONG g_patchCount;
	volatile LONG g_installed;
	LONG g_lastVersion;
	ULONGLONG g_lastChange;
	HANDLE g_section;
	SRWLOCK g_mapLock = SRWLOCK_INIT;
	volatile LONG g_isWindows11;
	volatile LONG g_perMonitorXaml;

	// Win10：explorer 里的 TrayClockWClass 子窗口。DLL 注入后子类化这些窗口，WM_PAINT 自绘多行文本。
	struct LegacyClock
	{
		HWND hwnd;
		HWND tray;
		CallbackRelay* relay;
		WNDPROC oldProc;
		int originalWidth;
		int currentWidth;
		int desiredWidth;
		int appliedExtra;
		int fontSize;
		UINT dpi;
		WCHAR fontFamily[CLOCKTAP_FONT_CAPACITY];
		HFONT timeFont;
		HFONT dateFont;
		int timeHeight;
		int dateHeight;
		int lineGap;
		volatile LONG active;
		volatile LONG timerInstalled;
		bool hidden;
		bool originallyVisible;
		bool customActive;
		bool layered;
		bool layeredFailed;
		bool originallyLayered;
		bool originalLayeredAttributesValid;
		COLORREF originalLayeredColorKey;
		BYTE originalLayeredAlpha;
		DWORD originalLayeredFlags;
	};

	LegacyClock g_clocks[CLOCKTAP_MAX_CLOCKS];
	volatile LONG g_clockCount;
	SRWLOCK g_clockLock = SRWLOCK_INIT;
	// 安装/卸载互斥：注入线程每 3 秒重扫任务栏，宿主线程可能同时在卸载，槽位复用必须串行化。
	SRWLOCK g_clockOpsLock = SRWLOCK_INIT;

	// Win10 托盘布局子类化：kind 0 = TrayNotifyWnd，1 = 托盘子窗口，2 = 任务栏任务按钮容器。
	struct LegacyTrayWindow
	{
		HWND hwnd;
		CallbackRelay* relay;
		WNDPROC oldProc;
		volatile LONG active;
		int kind;
		bool afterClock;
	};

	LegacyTrayWindow g_trayWindows[CLOCKTAP_MAX_TRAY_WINDOWS];
	LONG g_trayWindowCount;
	SRWLOCK g_trayWindowLock = SRWLOCK_INIT;

	struct ClockOpsGuard
	{
		ClockOpsGuard() { AcquireSRWLockExclusive(&g_clockOpsLock); }
		~ClockOpsGuard() { ReleaseSRWLockExclusive(&g_clockOpsLock); }
		ClockOpsGuard(const ClockOpsGuard&) = delete;
		ClockOpsGuard& operator=(const ClockOpsGuard&) = delete;
	};

	void Log(const wchar_t* format, ...)
	{
		static int enabled = -1;
		if (enabled < 0)
		{
			wchar_t value[16] = {};
			DWORD length = GetEnvironmentVariableW(L"CC_CLOCKTAP_DEBUG", value, _countof(value));
			enabled = (length > 0 && value[0] == L'1') ? 1 : 0;
		}
		if (enabled == 0)
			return;

		wchar_t buffer[1024] = {};
		va_list args;
		va_start(args, format);
		_vsnwprintf_s(buffer, _countof(buffer), _TRUNCATE, format, args);
		va_end(args);

		wchar_t path[MAX_PATH] = {};
		DWORD length = GetTempPathW(MAX_PATH, path);
		if (length == 0 || length >= MAX_PATH)
			return;
		wcscat_s(path, L"cc-clocktap.log");

		HANDLE file = CreateFileW(path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
		if (file == INVALID_HANDLE_VALUE)
			return;
		DWORD written = 0;
		SYSTEMTIME now;
		GetLocalTime(&now);
		wchar_t line[1200] = {};
		_snwprintf_s(line, _countof(line), _TRUNCATE, L"%02u:%02u:%02u %s\r\n", now.wHour, now.wMinute, now.wSecond, buffer);
		WriteFile(file, line, (DWORD)(wcslen(line) * sizeof(wchar_t)), &written, nullptr);
		CloseHandle(file);
	}

	bool CallerIsSystemTray(const void* caller)
	{
		HMODULE module = nullptr;
		HMODULE tray = GetModuleHandleW(L"SystemTray.dll");

		return tray && GetModuleHandleExW(
			GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
			reinterpret_cast<LPCWSTR>(caller), &module) && module == tray;
	}

	struct SharedSnapshot
	{
		bool usable;
		bool enabled;
		bool visible;
		int fontSize;
		int textAlign;
		int textColor;
		WCHAR fontFamily[CLOCKTAP_FONT_CAPACITY];
		int lineCount;
		WCHAR lines[CLOCKTAP_MAX_LINES][CLOCKTAP_LINE_CAPACITY];
		LONG monitorCount;
		ClockMonitorFormat monitors[CLOCKTAP_MAX_MONITORS];
	};

	// 读取共享内存：定长字符串；version 为序列锁，读写期间版本变化就放弃本次接管。
	bool ReadSharedSnapshot(SharedSnapshot& snapshot, bool fallback = false)
	{
		snapshot = {};

		AcquireSRWLockShared(&g_mapLock);
		ClockTapShared* shared = g_shared;
		if (!shared)
		{
			ReleaseSRWLockShared(&g_mapLock);
			return false;
		}
		LONG version = shared->version;
		if ((version & 1) != 0)
		{
			ReleaseSRWLockShared(&g_mapLock);
			return false;
		}
		MemoryBarrier();
		snapshot.enabled = shared->enabled != 0;
		snapshot.visible = shared->visible != 0;
		snapshot.fontSize = shared->fontSize;
		snapshot.textAlign = shared->textAlign;
		snapshot.textColor = shared->textColor;
		snapshot.monitorCount = shared->monitorCount;
		memcpy(snapshot.monitors, shared->monitors, sizeof(snapshot.monitors));
		wcsncpy_s(snapshot.fontFamily, _countof(snapshot.fontFamily), shared->fontFamily, _TRUNCATE);
		const ClockTextBlock& text = fallback && shared->fallback.lineCount > 0 && shared->fallback.lines[0][0] != L'\0'
			? shared->fallback : shared->text;
		snapshot.lineCount = text.lineCount;
		if (snapshot.lineCount < 0)
			snapshot.lineCount = 0;
		else if (snapshot.lineCount > CLOCKTAP_MAX_LINES)
			snapshot.lineCount = CLOCKTAP_MAX_LINES;
		for (int index = 0; index < CLOCKTAP_MAX_LINES; ++index)
			wcsncpy_s(snapshot.lines[index], CLOCKTAP_LINE_CAPACITY, text.lines[index], _TRUNCATE);
		MemoryBarrier();
		if (shared->version != version)
		{
			ReleaseSRWLockShared(&g_mapLock);
			return false;
		}

		// 宿主每秒都会发布一次，version 必然变化；长时间不变说明宿主已退出或卡死，交还系统原生文本。
		ULONGLONG now = GetTickCount64();
		if (version != g_lastVersion)
		{
			g_lastVersion = version;
			g_lastChange = now;
		}
		else if (g_lastChange != 0 && now - g_lastChange > 5000)
		{
			ReleaseSRWLockShared(&g_mapLock);
			return false;
		}

		bool usable = snapshot.enabled && snapshot.lineCount > 0 && snapshot.lines[0][0] != L'\0';
		ReleaseSRWLockShared(&g_mapLock);
		snapshot.usable = usable;
		return usable;
	}

	LONG MonitorFormat(HWND window, const SharedSnapshot& snapshot)
	{
		MONITORINFOEXW info = {};
		info.cbSize = sizeof(info);
		if (!GetMonitorInfoW(MonitorFromWindow(window, MONITOR_DEFAULTTONEAREST), &info))
			return 1;
		for (LONG i = 0; i < snapshot.monitorCount && i < CLOCKTAP_MAX_MONITORS; ++i)
			if (_wcsnicmp(info.szDevice, snapshot.monitors[i].deviceName, 32) == 0)
				return snapshot.monitors[i].mode;

		return 1;
	}

	bool UseCustomFormat(HWND window, const SharedSnapshot& snapshot)
	{
		return MonitorFormat(window, snapshot) == 1;
	}

	void JoinClockLines(wchar_t* out, size_t capacity, const WCHAR (*lines)[CLOCKTAP_LINE_CAPACITY], int count)
	{
		if (!out || capacity == 0)
			return;
		out[0] = L'\0';
		size_t position = 0;
		for (int index = 0; index < count; ++index)
		{
			if (index > 0 && position + 1 < capacity)
				out[position++] = L'\n';
			size_t length = wcslen(lines[index]);
			if (position + length >= capacity)
				length = capacity - 1 - position;
			if (length > 0)
			{
				memcpy(out + position, lines[index], length * sizeof(wchar_t));
				position += length;
			}
			out[position] = L'\0';
		}
	}

	// Windows 11 时间块可换行、日期块仅单行：两行以内沿用时间/日期分块，三行起全部放入时间块。
	void ComposeDisplayTexts(const SharedSnapshot& snapshot, wchar_t* timeText, size_t timeCapacity, wchar_t* dateText, size_t dateCapacity)
	{
		int count = snapshot.lineCount;
		if (count < 1)
			count = 1;
		if (count > CLOCKTAP_MAX_LINES)
			count = CLOCKTAP_MAX_LINES;
		if (count <= 2)
		{
			wcsncpy_s(timeText, timeCapacity, snapshot.lines[0], _TRUNCATE);
			if (count == 2)
				wcsncpy_s(dateText, dateCapacity, snapshot.lines[1], _TRUNCATE);
			else
				dateText[0] = L'\0';
		}
		else
		{
			JoinClockLines(timeText, timeCapacity, snapshot.lines, count);
			dateText[0] = L'\0';
		}
		// 系统时钟把空日期视为回退原生日期，空第二行用空格占位。
		if (dateText[0] == L'\0')
			wcsncpy_s(dateText, dateCapacity, L" ", _TRUNCATE);
	}

	bool ReadAllCustomSnapshot(SharedSnapshot& snapshot)
	{
		return ReadSharedSnapshot(snapshot, true) && AllCustom(snapshot.monitors, snapshot.monitorCount);
	}

	int WriteOut(const wchar_t* text, LPWSTR out, int capacity)
	{
		int length = (int)wcslen(text);
		int required = length + 1;
		if (!out || capacity <= 0)
			return required; // 查询所需字符数（含结尾 NUL）

		if (capacity < required)
		{
			SetLastError(ERROR_INSUFFICIENT_BUFFER);
			return 0;
		}

		memcpy(out, text, (size_t)required * sizeof(wchar_t));
		return required;
	}

	int WINAPI HookGetTimeFormatEx(LPCWSTR locale, DWORD flags, const SYSTEMTIME* time, LPCWSTR format, LPWSTR out, int capacity, const void* caller)
	{
		__try
		{
			if (!g_perMonitorXaml && format == nullptr && CallerIsSystemTray(caller))
			{
				SharedSnapshot snapshot = {};
				if (ReadAllCustomSnapshot(snapshot))
				{
					wchar_t timeText[CLOCKTAP_MAX_LINES * CLOCKTAP_LINE_CAPACITY] = {};
					wchar_t dateText[CLOCKTAP_LINE_CAPACITY] = {};
					ComposeDisplayTexts(snapshot, timeText, _countof(timeText), dateText, _countof(dateText));
					Log(L"GTF-SUB flags=0x%X text=%s", flags, timeText);
					return WriteOut(timeText, out, capacity);
				}
			}
		}
		__except (EXCEPTION_EXECUTE_HANDLER)
		{
			Log(L"GTF-EX 0x%X", GetExceptionCode());
		}
		return g_timeFormat(locale, flags, time, format, out, capacity);
	}

	int WINAPI HookGetDateFormatEx(LPCWSTR locale, DWORD flags, const SYSTEMTIME* time, LPCWSTR format, LPWSTR out, int capacity, LPCWSTR calendar, const void* caller)
	{
		__try
		{
			// 0x41 = DATE_SHORTDATE | DATE_AUTOLAYOUT，正是任务栏时钟第二行；长日期（0x42，悬停提示等）保持系统行为。
			if (!g_perMonitorXaml && format == nullptr && flags == 0x41 && CallerIsSystemTray(caller))
			{
				SharedSnapshot snapshot = {};
				if (ReadAllCustomSnapshot(snapshot))
				{
					wchar_t timeText[CLOCKTAP_MAX_LINES * CLOCKTAP_LINE_CAPACITY] = {};
					wchar_t dateText[CLOCKTAP_LINE_CAPACITY] = {};
					ComposeDisplayTexts(snapshot, timeText, _countof(timeText), dateText, _countof(dateText));
					Log(L"GDF-SUB flags=0x%X text=%s", flags, dateText);
					return WriteOut(dateText, out, capacity);
				}
			}
		}
		__except (EXCEPTION_EXECUTE_HANDLER)
		{
			Log(L"GDF-EX 0x%X", GetExceptionCode());
		}
		return g_dateFormat(locale, flags, time, format, out, capacity, calendar);
	}

	void PatchModule(HMODULE module)
	{
		BYTE* base = reinterpret_cast<BYTE*>(module);
		IMAGE_DOS_HEADER* dos = reinterpret_cast<IMAGE_DOS_HEADER*>(base);
		if (dos->e_magic != IMAGE_DOS_SIGNATURE)
			return;
		IMAGE_NT_HEADERS* nt = reinterpret_cast<IMAGE_NT_HEADERS*>(base + dos->e_lfanew);
		if (nt->Signature != IMAGE_NT_SIGNATURE)
			return;
		IMAGE_DATA_DIRECTORY directory = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
		if (directory.VirtualAddress == 0)
			return;

		IMAGE_IMPORT_DESCRIPTOR* descriptor = reinterpret_cast<IMAGE_IMPORT_DESCRIPTOR*>(base + directory.VirtualAddress);
		for (; descriptor->Name != 0; ++descriptor)
		{
			if (descriptor->OriginalFirstThunk == 0)
				continue;
			IMAGE_THUNK_DATA* names = reinterpret_cast<IMAGE_THUNK_DATA*>(base + descriptor->OriginalFirstThunk);
			IMAGE_THUNK_DATA* thunks = reinterpret_cast<IMAGE_THUNK_DATA*>(base + descriptor->FirstThunk);
			for (; names->u1.AddressOfData != 0; ++names, ++thunks)
			{
				if (IMAGE_SNAP_BY_ORDINAL(names->u1.Ordinal))
					continue;
				IMAGE_IMPORT_BY_NAME* import = reinterpret_cast<IMAGE_IMPORT_BY_NAME*>(base + names->u1.AddressOfData);
				const char* name = reinterpret_cast<const char*>(import->Name);
				ULONG_PTR hook = 0;
				if (strcmp(name, "GetTimeFormatEx") == 0)
					hook = reinterpret_cast<ULONG_PTR>(g_timeRelay->entry);
				else if (strcmp(name, "GetDateFormatEx") == 0)
					hook = reinterpret_cast<ULONG_PTR>(g_dateRelay->entry);
				if (hook == 0)
					continue;

				ULONG_PTR* slot = &thunks->u1.Function;
				if (*slot == hook)
					continue;

				DWORD protect = 0;
				if (!VirtualProtect(slot, sizeof(ULONG_PTR), PAGE_READWRITE, &protect))
					continue;
				LONG index = InterlockedIncrement(&g_patchCount) - 1;
				if (index < CLOCKTAP_MAX_PATCHES)
				{
					g_patches[index].slot = slot;
					g_patches[index].original = *slot;
					InterlockedExchangePointer(reinterpret_cast<void* volatile*>(slot), reinterpret_cast<void*>(hook));
				}
				else
				{
					InterlockedDecrement(&g_patchCount);
				}
				VirtualProtect(slot, sizeof(ULONG_PTR), protect, &protect);
			}
		}
	}

	void PatchModuleSafe(HMODULE module)
	{
		__try
		{
			PatchModule(module);
		}
		__except (EXCEPTION_EXECUTE_HANDLER)
		{
			Log(L"PATCH-FAIL module=%p code=0x%X", module, GetExceptionCode());
		}
	}

	void PatchAllModules()
	{
		HMODULE modules[512];
		DWORD needed = 0;
		if (!EnumProcessModules(GetCurrentProcess(), modules, sizeof(modules), &needed))
			return;
		DWORD count = needed / sizeof(HMODULE);
		if (count > _countof(modules))
			count = _countof(modules);
		for (DWORD i = 0; i < count; ++i)
		{
			if (modules[i] == nullptr)
				continue;

			PatchModuleSafe(modules[i]);
		}
	}

	void Uninstall()
	{
		if (InterlockedExchange(&g_installed, 0) == 0)
			return;
		LONG count = g_patchCount;
		for (LONG i = 0; i < count; ++i)
		{
			DWORD protect = 0;
			ULONG_PTR* slot = g_patches[i].slot;
			if (slot && VirtualProtect(slot, sizeof(ULONG_PTR), PAGE_READWRITE, &protect))
			{
				void* original = reinterpret_cast<void*>(g_patches[i].original);
				InterlockedCompareExchangePointer(reinterpret_cast<void* volatile*>(slot), original, g_timeRelay->entry);
				InterlockedCompareExchangePointer(reinterpret_cast<void* volatile*>(slot), original, g_dateRelay->entry);
				VirtualProtect(slot, sizeof(ULONG_PTR), protect, &protect);
			}
		}
		Log(L"UNINSTALL patches=%d", count);
	}

	// 宿主重启会新建同名共享内存，旧视图随之“冻结”；心跳超时后重新打开一次。
	bool RefreshMapping()
	{
		ULONGLONG now = GetTickCount64();
		if (g_shared != nullptr && g_lastChange != 0 && now - g_lastChange < 10000)
			return true;

		HANDLE mapping = OpenFileMappingW(FILE_MAP_READ, FALSE, CLOCKTAP_MAPPING_NAME);
		if (mapping == nullptr)
			return g_shared != nullptr;

		void* view = MapViewOfFile(mapping, FILE_MAP_READ, 0, 0, sizeof(ClockTapShared));
		if (view == nullptr)
		{
			CloseHandle(mapping);
			return g_shared != nullptr;
		}

		AcquireSRWLockExclusive(&g_mapLock);
		if (g_shared != nullptr)
			UnmapViewOfFile(g_shared);
		if (g_section != nullptr)
			CloseHandle(g_section);
		g_section = mapping;
		g_shared = reinterpret_cast<ClockTapShared*>(view);

		// 重映射本身不代表宿主还活着：旧视图冻结时 version 不变，不能重置心跳，
		// 否则每 10 秒重新打开一次就会让旧文本永久续命。只有版本前进才算新心跳。
		LONG version = g_shared->version;
		if (version != g_lastVersion)
		{
			g_lastVersion = version;
			g_lastChange = now;
		}
		ReleaseSRWLockExclusive(&g_mapLock);
		return true;
	}

	// ---------- Win10：子类化 TrayClockWClass 自绘 ----------

	bool IsWindows11OrGreater()
	{
		typedef LONG(WINAPI* PFN_RTLGETVERSION)(OSVERSIONINFOW*);
		HMODULE ntdll = GetModuleHandleW(L"ntdll.dll");
		if (!ntdll)
			return false;

		PFN_RTLGETVERSION getVersion =
			reinterpret_cast<PFN_RTLGETVERSION>(GetProcAddress(ntdll, "RtlGetVersion"));
		if (!getVersion)
			return false;

		OSVERSIONINFOW info = {};
		info.dwOSVersionInfoSize = sizeof(info);
		if (getVersion(&info) != 0)
			return false;

		return info.dwBuildNumber >= CLOCKTAP_WINDOWS11_BUILD;
	}

	int ClampInt(int value, int minimum, int maximum)
	{
		if (value < minimum)
			return minimum;
		if (value > maximum)
			return maximum;
		return value;
	}

	int ScaleForDpi(int value, UINT dpi)
	{
		return MulDiv(value, static_cast<int>(dpi), 96);
	}

	typedef UINT(WINAPI* PFN_GET_DPI_FOR_WINDOW)(HWND);

	UINT GetWindowDpiSafe(HWND hwnd)
	{
		static PFN_GET_DPI_FOR_WINDOW getDpiForWindow = nullptr;
		static bool resolved = false;
		if (!resolved)
		{
			HMODULE user32 = GetModuleHandleW(L"user32.dll");
			if (user32)
			{
				getDpiForWindow = reinterpret_cast<PFN_GET_DPI_FOR_WINDOW>(
					GetProcAddress(user32, "GetDpiForWindow"));
			}
			resolved = true;
		}

		if (getDpiForWindow)
		{
			UINT dpi = getDpiForWindow(hwnd);
			if (dpi != 0)
				return dpi;
		}

		HDC dc = GetDC(hwnd);
		if (!dc)
			return 96;
		int dpi = GetDeviceCaps(dc, LOGPIXELSX);
		ReleaseDC(hwnd, dc);
		return dpi > 0 ? static_cast<UINT>(dpi) : 96;
	}

	HFONT CreateClockFont(const wchar_t* face, int height, int weight)
	{
		LOGFONTW font = {};
		font.lfHeight = height;
		font.lfWeight = weight;
		font.lfCharSet = DEFAULT_CHARSET;
		font.lfQuality = CLEARTYPE_QUALITY;
		font.lfPitchAndFamily = DEFAULT_PITCH | FF_DONTCARE;
		wcsncpy_s(font.lfFaceName, LF_FACESIZE, face, _TRUNCATE);
		return CreateFontIndirectW(&font);
	}

	void DeleteClockFonts(LegacyClock* clock)
	{
		if (clock->timeFont)
		{
			DeleteObject(clock->timeFont);
			clock->timeFont = nullptr;
		}
		if (clock->dateFont)
		{
			DeleteObject(clock->dateFont);
			clock->dateFont = nullptr;
		}
	}

	int MeasureLine(HDC dc, HFONT font, const wchar_t* text);

	void EnsureClockFonts(LegacyClock* clock, const SharedSnapshot& snapshot, UINT dpi, int lineCount, int clientHeight, int availableWidth)
	{
		wchar_t face[CLOCKTAP_FONT_CAPACITY] = {};
		wcsncpy_s(face, _countof(face), snapshot.fontFamily[0] != L'\0' ? snapshot.fontFamily : L"Segoe UI", _TRUNCATE);

		int timeDips = ClampInt(snapshot.fontSize + 3, 10, 28);
		int dateDips = ClampInt(snapshot.fontSize, 8, 24);
		int gapDips = lineCount > 1 ? 2 : 0;
		if (clientHeight > 0)
		{
			int availableDips = MulDiv(clientHeight, 96, static_cast<int>(dpi));
			int total = timeDips + (lineCount - 1) * (dateDips + gapDips);
			if (total > availableDips && lineCount > 1)
			{
				gapDips = 0;
				total = timeDips + (lineCount - 1) * dateDips;
			}
			if (total > availableDips)
			{
				int scale = MulDiv(availableDips, 1000, total);
				timeDips = ClampInt(MulDiv(timeDips, scale, 1000), 5, timeDips);
				dateDips = ClampInt(MulDiv(dateDips, scale, 1000), 5, dateDips);
			}
		}

		int baseTimeHeight = ScaleForDpi(timeDips, dpi);
		int baseDateHeight = ScaleForDpi(dateDips, dpi);
		int gap = ScaleForDpi(gapDips, dpi);
		bool commonMatch = clock->timeFont && clock->dateFont
			&& clock->fontSize == snapshot.fontSize
			&& clock->dpi == dpi
			&& clock->lineGap == gap
			&& wcscmp(clock->fontFamily, face) == 0;
		bool baseMatch = commonMatch
			&& clock->timeHeight == baseTimeHeight
			&& clock->dateHeight == baseDateHeight;

		int finalTimeHeight = baseTimeHeight;
		int finalDateHeight = baseDateHeight;
		if (availableWidth > 0 && lineCount > 0)
		{
			int padding = ScaleForDpi(8, dpi);
			int limit = availableWidth - padding * 2;
			if (limit > 0)
			{
				HFONT measureTime = baseMatch ? clock->timeFont : CreateClockFont(face, -baseTimeHeight, FW_SEMIBOLD);
				HFONT measureDate = baseMatch ? clock->dateFont : CreateClockFont(face, -baseDateHeight, FW_NORMAL);
				HDC dc = GetDC(clock->hwnd);
				if (dc)
				{
					int contentWidth = 0;
					for (int index = 0; index < lineCount; ++index)
					{
						int width = MeasureLine(dc, index == 0 ? measureTime : measureDate, snapshot.lines[index]);
						if (width > contentWidth)
							contentWidth = width;
					}
					ReleaseDC(clock->hwnd, dc);
					if (contentWidth > limit)
					{
						int scale = MulDiv(limit, 1000, contentWidth);
						int fittedTimeDips = ClampInt(MulDiv(timeDips, scale, 1000), 5, timeDips);
						int fittedDateDips = ClampInt(MulDiv(dateDips, scale, 1000), 5, dateDips);
						finalTimeHeight = ScaleForDpi(fittedTimeDips, dpi);
						finalDateHeight = ScaleForDpi(fittedDateDips, dpi);
					}
				}
				if (!baseMatch)
				{
					if (measureTime)
						DeleteObject(measureTime);
					if (measureDate)
						DeleteObject(measureDate);
				}
			}
		}

		if (commonMatch
			&& clock->timeHeight == finalTimeHeight
			&& clock->dateHeight == finalDateHeight)
		{
			return;
		}

		DeleteClockFonts(clock);
		clock->timeFont = CreateClockFont(face, -finalTimeHeight, FW_SEMIBOLD);
		clock->dateFont = CreateClockFont(face, -finalDateHeight, FW_NORMAL);
		clock->fontSize = snapshot.fontSize;
		clock->dpi = dpi;
		clock->timeHeight = finalTimeHeight;
		clock->dateHeight = finalDateHeight;
		clock->lineGap = gap;
		wcsncpy_s(clock->fontFamily, _countof(clock->fontFamily), face, _TRUNCATE);
	}

	int MeasureLine(HDC dc, HFONT font, const wchar_t* text)
	{
		if (!dc || !font || !text || text[0] == L'\0')
			return 0;

		HGDIOBJ previous = SelectObject(dc, font);
		SIZE size = {};
		GetTextExtentPoint32W(dc, text, static_cast<int>(wcslen(text)), &size);
		if (previous)
			SelectObject(dc, previous);
		return size.cx;
	}

	LegacyClock* FindLegacyClock(HWND hwnd)
	{
		LegacyClock* found = nullptr;
		AcquireSRWLockShared(&g_clockLock);
		LONG count = g_clockCount;
		for (LONG index = 0; index < count; ++index)
		{
			if (g_clocks[index].active && g_clocks[index].hwnd == hwnd)
			{
				found = &g_clocks[index];
				break;
			}
		}
		ReleaseSRWLockShared(&g_clockLock);
		return found;
	}

	int GetClockWidth(LegacyClock* clock)
	{
		RECT rect = {};
		if (clock && clock->hwnd && GetWindowRect(clock->hwnd, &rect))
			return rect.right - rect.left;
		return clock ? clock->currentWidth : 0;
	}

	LegacyTrayWindow* FindLegacyTrayWindow(HWND hwnd)
	{
		LegacyTrayWindow* found = nullptr;
		AcquireSRWLockShared(&g_trayWindowLock);
		for (LONG index = 0; index < g_trayWindowCount; ++index)
		{
			if (g_trayWindows[index].active && g_trayWindows[index].hwnd == hwnd)
			{
				found = &g_trayWindows[index];
				break;
			}
		}
		ReleaseSRWLockShared(&g_trayWindowLock);
		return found;
	}

	bool IsLegacyTrayManaged(HWND tray)
	{
		if (!tray)
			return false;
		bool found = false;
		AcquireSRWLockShared(&g_trayWindowLock);
		for (LONG index = 0; index < g_trayWindowCount; ++index)
		{
			if (g_trayWindows[index].active && g_trayWindows[index].kind == 0 && g_trayWindows[index].hwnd == tray)
			{
				found = true;
				break;
			}
		}
		ReleaseSRWLockShared(&g_trayWindowLock);
		return found;
	}

	int LegacyExtraForTray(HWND tray)
	{
		if (!tray)
			return 0;
		int extra = 0;
		AcquireSRWLockShared(&g_clockLock);
		for (LONG index = 0; index < g_clockCount; ++index)
		{
			LegacyClock* clock = &g_clocks[index];
			if (!clock->active || !clock->hwnd || !clock->customActive || clock->tray != tray)
				continue;
			if (clock->desiredWidth > clock->originalWidth)
			{
				int delta = clock->desiredWidth - clock->originalWidth;
				if (delta > extra)
					extra = delta;
			}
		}
		ReleaseSRWLockShared(&g_clockLock);
		return extra;
	}

	void RelayoutLegacyTaskbar(HWND clockHwnd)
	{
		HWND taskbar = GetAncestor(clockHwnd, GA_ROOT);
		if (!taskbar)
			return;

		RECT client = {};
		if (!GetClientRect(taskbar, &client))
			return;
		int width = client.right - client.left;
		int height = client.bottom - client.top;

		wchar_t className[64] = {};
		GetClassNameW(taskbar, className, _countof(className));
		DWORD_PTR result = 0;
		if (wcscmp(className, L"Shell_SecondaryTrayWnd") == 0)
		{
			WINDOWPOS position = {};
			position.hwnd = taskbar;
			position.cx = width;
			position.cy = height;
			position.flags = SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE;
			SendMessageTimeoutW(taskbar, WM_WINDOWPOSCHANGED, 0, reinterpret_cast<LPARAM>(&position),
				SMTO_ABORTIFHUNG | SMTO_BLOCK, 1000, &result);
		}
		else
		{
			SendMessageTimeoutW(taskbar, WM_SIZE, SIZE_RESTORED, MAKELPARAM(width, height),
				SMTO_ABORTIFHUNG | SMTO_BLOCK, 1000, &result);
		}
	}

	void ResizeClock(LegacyClock* clock, int width)
	{
		if (!clock || !clock->hwnd || width < 1)
			return;

		RECT rect = {};
		if (!GetWindowRect(clock->hwnd, &rect))
			return;

		HWND parent = GetParent(clock->hwnd);
		POINT points[2] = { {rect.left, rect.top}, {rect.right, rect.bottom} };
		if (parent)
			MapWindowPoints(HWND_DESKTOP, parent, points, 2);

		int height = points[1].y - points[0].y;
		int left = points[1].x - width;
		SetWindowPos(
			clock->hwnd,
			nullptr,
			left,
			points[0].y,
			width,
			height,
			SWP_NOZORDER | SWP_NOACTIVATE);
		clock->currentWidth = GetClockWidth(clock);
	}

	bool IsVerticalTaskbar(HWND clockHwnd)
	{
		HWND taskbar = GetAncestor(clockHwnd, GA_ROOT);
		RECT rect = {};
		if (!taskbar || !GetWindowRect(taskbar, &rect))
			return false;

		return rect.bottom - rect.top > rect.right - rect.left;
	}

	// 时钟可占用的最大宽度：按任务栏宽度限制额外扩展，避免无限覆盖任务栏；竖排任务栏保持原宽。
	int LegacyAvailableWidth(LegacyClock* clock, UINT dpi)
	{
		if (!clock || !clock->hwnd)
			return 0;
		if (IsVerticalTaskbar(clock->hwnd))
			return clock->originalWidth;

		int extra = ScaleForDpi(240, dpi);
		HWND taskbar = GetAncestor(clock->hwnd, GA_ROOT);
		RECT taskbarClient = {};
		if (taskbar && GetClientRect(taskbar, &taskbarClient))
		{
			int limit = (taskbarClient.right - taskbarClient.left) / 3;
			if (extra > limit)
				extra = limit;
		}

		return clock->originalWidth + (extra > 0 ? extra : 0);
	}

	COLORREF TextColorForBackground(COLORREF background)
	{
		int luminance = (GetRValue(background) * 299 + GetGValue(background) * 587 + GetBValue(background) * 114) / 1000;
		return luminance < 128 ? RGB(255, 255, 255) : RGB(0, 0, 0);
	}

	// 从屏幕取时钟左上角空白处的像素，得到 DWM 合成后的任务栏背景（含透明、强调色与浅色主题）。
	COLORREF SampleLegacyBackground(HWND hwnd)
	{
		if (!hwnd)
			return CLR_INVALID;

		POINT point = { 1, 1 };
		if (!ClientToScreen(hwnd, &point))
			return CLR_INVALID;

		HDC screen = GetDC(nullptr);
		if (!screen)
			return CLR_INVALID;
		COLORREF color = GetPixel(screen, point.x, point.y);
		ReleaseDC(nullptr, screen);
		return color;
	}

	COLORREF FallbackLegacyBackground()
	{
		HIGHCONTRASTW contrast = {};
		contrast.cbSize = sizeof(contrast);
		if (SystemParametersInfoW(SPI_GETHIGHCONTRAST, sizeof(contrast), &contrast, 0)
			&& (contrast.dwFlags & HCF_HIGHCONTRASTON) != 0)
		{
			return GetSysColor(COLOR_WINDOW);
		}

		DWORD light = 0;
		DWORD size = sizeof(light);
		if (RegGetValueW(
			HKEY_CURRENT_USER,
			L"Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize",
			L"SystemUsesLightTheme",
			RRF_RT_REG_DWORD,
			nullptr,
			&light,
			&size) == ERROR_SUCCESS && light != 0)
		{
			return RGB(255, 255, 255);
		}

		return RGB(0, 0, 0);
	}

	COLORREF ResolveLegacyForeground(const SharedSnapshot& snapshot, COLORREF background)
	{
		if (snapshot.textColor != 0)
			return static_cast<COLORREF>(snapshot.textColor);
		return TextColorForBackground(background);
	}

	UINT LegacyTextAlignment(int textAlign)
	{
		if (textAlign == 1)
			return DT_CENTER;
		if (textAlign == 2)
			return DT_LEFT;
		return DT_RIGHT;
	}

	void DrawLegacyLines(HDC dc, const LegacyClock* clock, const SharedSnapshot& snapshot, const RECT& area, UINT dpi)
	{
		int lineCount = ClampInt(snapshot.lineCount, 1, CLOCKTAP_MAX_LINES);
		int total = clock->timeHeight + (lineCount - 1) * (clock->lineGap + clock->dateHeight);
		int top = area.top + (area.bottom - area.top - total) / 2;
		if (top < area.top)
			top = area.top;

		int padding = ScaleForDpi(6, dpi);
		UINT align = LegacyTextAlignment(snapshot.textAlign);
		int y = top;
		for (int index = 0; index < lineCount; ++index)
		{
			int height = index == 0 ? clock->timeHeight : clock->dateHeight;
			HFONT font = index == 0 ? clock->timeFont : clock->dateFont;
			if (font)
			{
				RECT lineRect = { area.left + padding, y, area.right - padding, y + height };
				HGDIOBJ previous = SelectObject(dc, font);
				DrawTextW(dc, snapshot.lines[index], -1, &lineRect,
					DT_SINGLELINE | DT_VCENTER | DT_END_ELLIPSIS | DT_NOPREFIX | align);
				if (previous)
					SelectObject(dc, previous);
			}
			y += height;
			if (index + 1 < lineCount)
				y += clock->lineGap;
		}
	}

	void CaptureLegacyLayeredState(LegacyClock* clock)
	{
		clock->originallyLayered = false;
		clock->originalLayeredAttributesValid = false;
		clock->originalLayeredColorKey = 0;
		clock->originalLayeredAlpha = 255;
		clock->originalLayeredFlags = 0;
		if (!clock->hwnd)
			return;

		LONG_PTR style = GetWindowLongPtrW(clock->hwnd, GWL_EXSTYLE);
		if ((style & WS_EX_LAYERED) == 0)
			return;

		clock->originallyLayered = true;
		COLORREF key = 0;
		BYTE alpha = 0;
		DWORD flags = 0;
		if (GetLayeredWindowAttributes(clock->hwnd, &key, &alpha, &flags))
		{
			clock->originalLayeredAttributesValid = true;
			clock->originalLayeredColorKey = key;
			clock->originalLayeredAlpha = alpha;
			clock->originalLayeredFlags = flags;
		}
	}

	// 任务栏背景可能是 DWM 合成的透明材质，不能整块填充不透明颜色；用 WS_EX_LAYERED 逐像素自绘保留透明。
	void SetLegacyLayered(LegacyClock* clock, bool enabled)
	{
		if (!clock || !clock->hwnd || !clock->active)
			return;
		if (clock->layered == enabled)
			return;

		LONG_PTR style = GetWindowLongPtrW(clock->hwnd, GWL_EXSTYLE);
		if (enabled)
		{
			if ((style & WS_EX_LAYERED) == 0)
			{
				SetWindowLongPtrW(clock->hwnd, GWL_EXSTYLE, style | WS_EX_LAYERED);
				SetWindowPos(clock->hwnd, nullptr, 0, 0, 0, 0,
					SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
			}
			clock->layered = true;
			Log(L"LEGACY-LAYERED on hwnd=%p", clock->hwnd);
			return;
		}

		if (!clock->originallyLayered && (style & WS_EX_LAYERED) != 0)
		{
			SetWindowLongPtrW(clock->hwnd, GWL_EXSTYLE, style & ~static_cast<LONG_PTR>(WS_EX_LAYERED));
			SetWindowPos(clock->hwnd, nullptr, 0, 0, 0, 0,
				SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
		}
		else if (clock->originallyLayered && clock->originalLayeredAttributesValid)
		{
			SetLayeredWindowAttributes(clock->hwnd, clock->originalLayeredColorKey, clock->originalLayeredAlpha, clock->originalLayeredFlags);
		}
		clock->layered = false;
		Log(L"LEGACY-LAYERED off hwnd=%p", clock->hwnd);
	}

	void UpdateLegacyClock(LegacyClock* clock)
	{
		if (!clock || !clock->active)
			return;

		SharedSnapshot snapshot = {};
		bool usable = ReadSharedSnapshot(snapshot);
		bool hide = usable && MonitorFormat(clock->hwnd, snapshot) == 2;
		if (hide != clock->hidden)
		{
			ShowWindow(clock->hwnd, hide ? SW_HIDE : (clock->originallyVisible ? SW_SHOWNOACTIVATE : SW_HIDE));
			clock->hidden = hide;
		}
		bool custom = usable && !hide && snapshot.visible && UseCustomFormat(clock->hwnd, snapshot);
		if (!custom)
		{
			bool hadExtra = clock->appliedExtra != 0;
			clock->customActive = false;
			clock->desiredWidth = 0;
			clock->appliedExtra = 0;
			clock->layeredFailed = false;
			SetLegacyLayered(clock, false);
			if (hadExtra)
				RelayoutLegacyTaskbar(clock->hwnd);
			if (GetClockWidth(clock) != clock->originalWidth)
				ResizeClock(clock, clock->originalWidth);
			InvalidateRect(clock->hwnd, nullptr, TRUE);
			return;
		}

		UINT dpi = GetWindowDpiSafe(clock->hwnd);
		int lineCount = ClampInt(snapshot.lineCount, 1, CLOCKTAP_MAX_LINES);
		RECT client = {};
		GetClientRect(clock->hwnd, &client);
		int availableWidth = LegacyAvailableWidth(clock, dpi);
		EnsureClockFonts(clock, snapshot, dpi, lineCount, client.bottom - client.top, availableWidth);

		int contentWidth = 0;
		HDC dc = GetDC(clock->hwnd);
		if (dc)
		{
			for (int index = 0; index < lineCount; ++index)
			{
				int width = MeasureLine(dc, index == 0 ? clock->timeFont : clock->dateFont, snapshot.lines[index]);
				if (width > contentWidth)
					contentWidth = width;
			}
			ReleaseDC(clock->hwnd, dc);
		}

		int padding = ScaleForDpi(8, dpi);
		int desired = contentWidth + padding * 2;
		int maxWidth = availableWidth > 0 ? availableWidth : desired;
		if (maxWidth < clock->originalWidth)
			maxWidth = clock->originalWidth;
		if (desired > maxWidth)
			desired = maxWidth;
		if (desired < clock->originalWidth)
			desired = clock->originalWidth;

		clock->desiredWidth = desired;
		clock->customActive = true;
		if (!clock->layeredFailed)
			SetLegacyLayered(clock, true);
		int extra = desired - clock->originalWidth;
		if (extra < 0)
			extra = 0;
		if (IsLegacyTrayManaged(GetParent(clock->hwnd)))
		{
			if (extra != clock->appliedExtra)
			{
				clock->appliedExtra = extra;
				RelayoutLegacyTaskbar(clock->hwnd);
				Log(L"LEGACY-RESIZE hwnd=%p width=%d original=%d", clock->hwnd, desired, clock->originalWidth);
			}
		}
		else
		{
			clock->appliedExtra = 0;
		}
		InvalidateRect(clock->hwnd, nullptr, FALSE);
	}

	bool PaintLegacyClockLayered(LegacyClock* clock)
	{
		if (!clock || !clock->active || !clock->hwnd)
			return false;

		SharedSnapshot snapshot = {};
		if (!ReadSharedSnapshot(snapshot) || !snapshot.visible || !UseCustomFormat(clock->hwnd, snapshot))
			return true;

		RECT client = {};
		GetClientRect(clock->hwnd, &client);
		int width = client.right - client.left;
		int height = client.bottom - client.top;
		if (width <= 0 || height <= 0)
			return true;

		UINT dpi = GetWindowDpiSafe(clock->hwnd);
		int lineCount = ClampInt(snapshot.lineCount, 1, CLOCKTAP_MAX_LINES);
		int availableWidth = LegacyAvailableWidth(clock, dpi);
		if (availableWidth <= 0 || availableWidth > width)
			availableWidth = width;
		EnsureClockFonts(clock, snapshot, dpi, lineCount, height, availableWidth);

		HDC windowDc = GetDC(clock->hwnd);
		HDC memoryDc = windowDc ? CreateCompatibleDC(windowDc) : CreateCompatibleDC(nullptr);
		if (!memoryDc)
		{
			if (windowDc)
				ReleaseDC(clock->hwnd, windowDc);
			return false;
		}

		BITMAPINFO info = {};
		info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
		info.bmiHeader.biWidth = width;
		info.bmiHeader.biHeight = -height;
		info.bmiHeader.biPlanes = 1;
		info.bmiHeader.biBitCount = 32;
		info.bmiHeader.biCompression = BI_RGB;
		void* pixels = nullptr;
		HBITMAP bitmap = CreateDIBSection(memoryDc, &info, DIB_RGB_COLORS, &pixels, nullptr, 0);
		if (!bitmap || !pixels)
		{
			if (bitmap)
				DeleteObject(bitmap);
			DeleteDC(memoryDc);
			if (windowDc)
				ReleaseDC(clock->hwnd, windowDc);
			return false;
		}

		HGDIOBJ previousBitmap = SelectObject(memoryDc, bitmap);
		size_t pixelCount = static_cast<size_t>(width) * static_cast<size_t>(height);
		memset(pixels, 0, pixelCount * 4);
		SetBkMode(memoryDc, TRANSPARENT);
		SetBkColor(memoryDc, RGB(0, 0, 0));
		SetTextColor(memoryDc, RGB(255, 255, 255));

		RECT area = { 0, 0, width, height };
		DrawLegacyLines(memoryDc, clock, snapshot, area, dpi);

		COLORREF background = SampleLegacyBackground(clock->hwnd);
		if (background == CLR_INVALID)
			background = FallbackLegacyBackground();
		COLORREF foreground = ResolveLegacyForeground(snapshot, background);
		BYTE red = GetRValue(foreground);
		BYTE green = GetGValue(foreground);
		BYTE blue = GetBValue(foreground);
		BYTE* pixel = static_cast<BYTE*>(pixels);
		for (size_t index = 0; index < pixelCount; ++index, pixel += 4)
		{
			BYTE coverage = pixel[0];
			if (pixel[1] > coverage)
				coverage = pixel[1];
			if (pixel[2] > coverage)
				coverage = pixel[2];
			if (coverage == 0)
			{
				// alpha=1 保持视觉透明，同时让分层窗口仍能接收整个矩形的鼠标消息（悬停提示与原生点击）。
				pixel[0] = 0;
				pixel[1] = 0;
				pixel[2] = 0;
				pixel[3] = 1;
				continue;
			}
			pixel[0] = static_cast<BYTE>((static_cast<unsigned>(blue) * coverage) / 255);
			pixel[1] = static_cast<BYTE>((static_cast<unsigned>(green) * coverage) / 255);
			pixel[2] = static_cast<BYTE>((static_cast<unsigned>(red) * coverage) / 255);
			pixel[3] = coverage;
		}

		POINT source = { 0, 0 };
		SIZE size = { width, height };
		BLENDFUNCTION blend = {};
		blend.BlendOp = AC_SRC_OVER;
		blend.SourceConstantAlpha = 255;
		blend.AlphaFormat = AC_SRC_ALPHA;
		BOOL updated = UpdateLayeredWindow(clock->hwnd, nullptr, nullptr, &size, memoryDc, &source, 0, &blend, ULW_ALPHA);
		if (!updated)
			Log(L"LEGACY-LAYERED update failed hwnd=%p err=%lu", clock->hwnd, GetLastError());

		if (previousBitmap)
			SelectObject(memoryDc, previousBitmap);
		DeleteObject(bitmap);
		DeleteDC(memoryDc);
		if (windowDc)
			ReleaseDC(clock->hwnd, windowDc);
		return updated != FALSE;
	}

	// 逐像素透明不可用时的降级绘制；用屏幕采样色填充，避免旧实现取窗口 DC 得到白底。
	void PaintLegacyClockGdi(LegacyClock* clock)
	{
		if (!clock || !clock->active || !clock->hwnd)
			return;

		SharedSnapshot snapshot = {};
		if (!ReadSharedSnapshot(snapshot) || !snapshot.visible || !UseCustomFormat(clock->hwnd, snapshot))
			return;

		RECT client = {};
		GetClientRect(clock->hwnd, &client);
		if (client.right <= client.left || client.bottom <= client.top)
			return;

		UINT dpi = GetWindowDpiSafe(clock->hwnd);
		int lineCount = ClampInt(snapshot.lineCount, 1, CLOCKTAP_MAX_LINES);
		int availableWidth = LegacyAvailableWidth(clock, dpi);
		int clientWidth = client.right - client.left;
		if (availableWidth <= 0 || availableWidth > clientWidth)
			availableWidth = clientWidth;
		EnsureClockFonts(clock, snapshot, dpi, lineCount, client.bottom - client.top, availableWidth);

		HDC dc = GetDC(clock->hwnd);
		if (!dc)
			return;

		COLORREF background = SampleLegacyBackground(clock->hwnd);
		if (background == CLR_INVALID)
			background = GetSysColor(COLOR_3DFACE);
		HBRUSH brush = CreateSolidBrush(background);
		if (brush)
		{
			FillRect(dc, &client, brush);
			DeleteObject(brush);
		}

		COLORREF foreground = ResolveLegacyForeground(snapshot, background);
		SetBkMode(dc, TRANSPARENT);
		SetTextColor(dc, foreground);
		DrawLegacyLines(dc, clock, snapshot, client, dpi);
		ReleaseDC(clock->hwnd, dc);
	}

	LRESULT CALLBACK LegacyClockProc(HWND hwnd, UINT message, WPARAM wParam, LPARAM lParam)
	{
		LegacyClock* clock = FindLegacyClock(hwnd);
		if (!clock || !clock->oldProc)
			return DefWindowProcW(hwnd, message, wParam, lParam);

		switch (message)
		{
		case WM_PAINT:
		{
			if (clock->layered)
			{
				PAINTSTRUCT paint = {};
				HDC paintDc = BeginPaint(hwnd, &paint);
				if (paintDc)
					EndPaint(hwnd, &paint);
				if (!PaintLegacyClockLayered(clock))
				{
					clock->layeredFailed = true;
					SetLegacyLayered(clock, false);
					InvalidateRect(hwnd, nullptr, TRUE);
				}
				return 0;
			}

			LRESULT result = CallWindowProcW(clock->oldProc, hwnd, message, wParam, lParam);
			if (clock->customActive)
				PaintLegacyClockGdi(clock);
			return result;
		}
		case WM_ERASEBKGND:
			if (clock->layered)
				return 1;
			break;
		case WM_WINDOWPOSCHANGING:
		{
			LRESULT result = CallWindowProcW(clock->oldProc, hwnd, message, wParam, lParam);
			WINDOWPOS* position = reinterpret_cast<WINDOWPOS*>(lParam);
			if (clock->customActive && clock->desiredWidth > clock->originalWidth && position != nullptr
				&& IsLegacyTrayManaged(GetParent(hwnd)))
			{
				// 托盘区及其余子窗口已按 extra 调整：时钟保持原生相对 x，只需把宽度设为自适应值。
				if ((position->flags & SWP_NOSIZE) != 0)
					position->flags &= ~static_cast<UINT>(SWP_NOSIZE);
				position->cx = clock->desiredWidth;
			}
			return result;
		}
		case WM_SIZE:
			clock->currentWidth = GetClockWidth(clock);
			break;
		case WM_TIMER:
			if (wParam == CLOCKTAP_CLOCK_TIMER)
			{
				UpdateLegacyClock(clock);
				return 0;
			}
			break;
		case CLOCKTAP_MSG_INSTALL:
			// 由窗口所属线程安装定时器，WM_TIMER 才能回到这里。
			SetTimer(hwnd, CLOCKTAP_CLOCK_TIMER, 1000, nullptr);
			InterlockedExchange(&clock->timerInstalled, 1);
			UpdateLegacyClock(clock);
			InvalidateRect(hwnd, nullptr, TRUE);
			Log(L"LEGACY-TIMER hwnd=%p", hwnd);
			return 0;
		case CLOCKTAP_MSG_UNINSTALL:
		{
			KillTimer(hwnd, CLOCKTAP_CLOCK_TIMER);
			if (clock->hidden && clock->originallyVisible)
				ShowWindow(hwnd, SW_SHOWNOACTIVATE);
			clock->hidden = false;
			clock->customActive = false;
			clock->desiredWidth = 0;
			clock->appliedExtra = 0;
			clock->layeredFailed = false;
			SetLegacyLayered(clock, false);
			InterlockedExchange(&clock->timerInstalled, 0);
			if (GetClockWidth(clock) != clock->originalWidth)
				ResizeClock(clock, clock->originalWidth);

			WNDPROC oldProc = clock->oldProc;
			InterlockedExchangePointer(&clock->relay->target, reinterpret_cast<void*>(oldProc));
			InterlockedExchange(&clock->active, 0);
			clock->hwnd = nullptr;
			clock->tray = nullptr;
			clock->oldProc = nullptr;
			DeleteClockFonts(clock);
			if (GetWindowLongPtrW(hwnd, GWLP_WNDPROC) == reinterpret_cast<LONG_PTR>(clock->relay->entry))
				SetWindowLongPtrW(hwnd, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(oldProc));
			InvalidateRect(hwnd, nullptr, TRUE);
			Log(L"LEGACY-UNINSTALL hwnd=%p", hwnd);
			return 0;
		}
		case WM_DPICHANGED:
			if (clock->dpi != 0)
			{
				UINT newDpi = GetWindowDpiSafe(hwnd);
				clock->originalWidth = MulDiv(clock->originalWidth, static_cast<int>(newDpi), static_cast<int>(clock->dpi));
				clock->currentWidth = clock->originalWidth;
			}
			DeleteClockFonts(clock);
			UpdateLegacyClock(clock);
			break;
		case WM_THEMECHANGED:
		case WM_SETTINGCHANGE:
			clock->layeredFailed = false;
			UpdateLegacyClock(clock);
			break;
		case WM_DESTROY:
			KillTimer(hwnd, CLOCKTAP_CLOCK_TIMER);
			if (clock->hidden && clock->originallyVisible)
				ShowWindow(hwnd, SW_SHOWNOACTIVATE);
			clock->hidden = false;
			clock->customActive = false;
			clock->desiredWidth = 0;
			clock->appliedExtra = 0;
			clock->layered = false;
			clock->layeredFailed = false;
			InterlockedExchange(&clock->timerInstalled, 0);
			// 保留记录，等 WM_NCDESTROY 先把消息转发给原窗口过程后再退役；
			// 否则这里清掉 active 会让 NCDESTROY 找不到 oldProc，跳过一次清理。
			return CallWindowProcW(clock->oldProc, hwnd, message, wParam, lParam);
		case WM_NCDESTROY:
		{
			LRESULT result = CallWindowProcW(clock->oldProc, hwnd, message, wParam, lParam);
			clock->active = 0;
			clock->hwnd = nullptr;
			clock->tray = nullptr;
			clock->customActive = false;
			clock->desiredWidth = 0;
			clock->appliedExtra = 0;
			clock->layered = false;
			clock->layeredFailed = false;
			InterlockedExchangePointer(&clock->relay->target, reinterpret_cast<void*>(clock->oldProc));
			clock->oldProc = nullptr;
			InterlockedExchange(&clock->timerInstalled, 0);
			DeleteClockFonts(clock);
			return result;
		}
		default:
			break;
		}

		return CallWindowProcW(clock->oldProc, hwnd, message, wParam, lParam);
	}

	LRESULT CALLBACK LegacyTrayWindowProc(HWND hwnd, UINT message, WPARAM wParam, LPARAM lParam)
	{
		LegacyTrayWindow* entry = FindLegacyTrayWindow(hwnd);
		if (!entry || !entry->oldProc)
			return DefWindowProcW(hwnd, message, wParam, lParam);

		switch (message)
		{
		case WM_WINDOWPOSCHANGING:
		{
			LRESULT result = CallWindowProcW(entry->oldProc, hwnd, message, wParam, lParam);
			WINDOWPOS* position = reinterpret_cast<WINDOWPOS*>(lParam);
			if (position != nullptr)
			{
				HWND tray = nullptr;
				if (entry->kind == 0)
					tray = hwnd;
				else if (entry->kind == 1)
					tray = GetParent(hwnd);
				else
					tray = FindWindowExW(GetAncestor(hwnd, GA_ROOT), nullptr, L"TrayNotifyWnd", nullptr);
				int extra = LegacyExtraForTray(tray);
				if (extra > 0 && !IsVerticalTaskbar(hwnd))
				{
					if (entry->kind == 0)
					{
						if ((position->flags & (SWP_NOMOVE | SWP_NOSIZE)) == 0)
						{
							position->x -= extra;
							position->cx += extra;
						}
					}
					else if (entry->kind == 1)
					{
						if (entry->afterClock && (position->flags & SWP_NOMOVE) == 0)
							position->x += extra;
					}
					else if ((position->flags & SWP_NOSIZE) == 0)
					{
						int width = position->cx - extra;
						position->cx = width > 0 ? width : 1;
					}
				}
			}
			return result;
		}
		case CLOCKTAP_MSG_TRAY_UNINSTALL:
		{
			WNDPROC oldProc = entry->oldProc;
			InterlockedExchangePointer(&entry->relay->target, reinterpret_cast<void*>(oldProc));
			InterlockedExchange(&entry->active, 0);
			entry->hwnd = nullptr;
			entry->oldProc = nullptr;
			if (GetWindowLongPtrW(hwnd, GWLP_WNDPROC) == reinterpret_cast<LONG_PTR>(entry->relay->entry))
				SetWindowLongPtrW(hwnd, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(oldProc));
			return 0;
		}
		case WM_NCDESTROY:
		{
			LRESULT result = CallWindowProcW(entry->oldProc, hwnd, message, wParam, lParam);
			InterlockedExchangePointer(&entry->relay->target, reinterpret_cast<void*>(entry->oldProc));
			InterlockedExchange(&entry->active, 0);
			entry->hwnd = nullptr;
			entry->oldProc = nullptr;
			return result;
		}
		default:
			break;
		}
		return CallWindowProcW(entry->oldProc, hwnd, message, wParam, lParam);
	}

	void InstallLegacyTrayWindow(HWND hwnd, int kind, bool afterClock)
	{
		if (!hwnd || !IsWindow(hwnd))
			return;
		WNDPROC oldProc = reinterpret_cast<WNDPROC>(GetWindowLongPtrW(hwnd, GWLP_WNDPROC));
		if (!oldProc)
			return;

		CallbackRelay* relay = nullptr;
		AcquireSRWLockExclusive(&g_trayWindowLock);
		LONG index = -1;
		for (LONG i = 0; i < g_trayWindowCount; ++i)
		{
			LegacyTrayWindow* entry = &g_trayWindows[i];
			if (entry->active && !IsWindow(entry->hwnd))
			{
				entry->active = 0;
				entry->hwnd = nullptr;
				entry->oldProc = nullptr;
			}
			if (entry->active && entry->hwnd == hwnd)
			{
				if (kind == 1)
					entry->afterClock = afterClock;
				index = -2;
				break;
			}
			if (!entry->active && index < 0)
				index = i;
		}
		if (index != -2 && index >= 0 && g_trayWindows[index].relay
			&& oldProc == reinterpret_cast<WNDPROC>(g_trayWindows[index].relay->entry))
		{
			index = -2;
		}
		if (index != -2 && index < 0 && g_trayWindowCount < CLOCKTAP_MAX_TRAY_WINDOWS)
			index = g_trayWindowCount++;
		if (index >= 0)
		{
			relay = CreateRelay(reinterpret_cast<void*>(LegacyTrayWindowProc), 4);
			if (!relay)
			{
				ReleaseSRWLockExclusive(&g_trayWindowLock);
				return;
			}
			LegacyTrayWindow* entry = &g_trayWindows[index];
			entry->relay = relay;
			entry->hwnd = hwnd;
			entry->oldProc = oldProc;
			entry->kind = kind;
			entry->afterClock = afterClock;
			entry->active = 1;
		}
		ReleaseSRWLockExclusive(&g_trayWindowLock);

		if (index >= 0)
			SetWindowLongPtrW(hwnd, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(relay->entry));
	}

	bool LegacyChildAfterClock(HWND child, HWND clock)
	{
		if (!child || !clock)
			return false;
		RECT childRect = {};
		RECT clockRect = {};
		if (!GetWindowRect(child, &childRect) || !GetWindowRect(clock, &clockRect))
			return false;
		return childRect.left + childRect.right > clockRect.left + clockRect.right;
	}

	void InstallLegacyTaskListWindows(HWND parent, int depth)
	{
		if (!parent || depth > 2)
			return;
		for (HWND child = GetWindow(parent, GW_CHILD); child; child = GetWindow(child, GW_HWNDNEXT))
		{
			wchar_t className[64] = {};
			if (GetClassNameW(child, className, _countof(className)) == 0)
				continue;
			bool taskList = wcscmp(className, L"MSTaskSwWClass") == 0
				|| wcscmp(className, L"MSTaskListWClass") == 0
				|| wcscmp(className, L"ReBarWindow32") == 0;
			if (taskList)
				InstallLegacyTrayWindow(child, 2, false);
			if (wcscmp(className, L"MSTaskSwWClass") == 0)
				InstallLegacyTaskListWindows(child, depth + 1);
		}
	}

	void InstallLegacyTaskbarWindows(HWND taskbar, HWND tray, HWND clock)
	{
		if (!taskbar || !tray || !IsWindow(tray))
			return;
		InstallLegacyTrayWindow(tray, 0, false);
		for (HWND child = GetWindow(tray, GW_CHILD); child; child = GetWindow(child, GW_HWNDNEXT))
		{
			if (child != clock)
				InstallLegacyTrayWindow(child, 1, LegacyChildAfterClock(child, clock));
		}
		InstallLegacyTaskListWindows(taskbar, 0);
	}

	void InstallLegacyClock(HWND hwnd)
	{
		if (!hwnd || !IsWindow(hwnd))
			return;

		WNDPROC oldProc = reinterpret_cast<WNDPROC>(GetWindowLongPtrW(hwnd, GWLP_WNDPROC));
		if (!oldProc)
			return;

		LONG index = -1;
		bool needsTimerInstall = false;
		AcquireSRWLockExclusive(&g_clockLock);
		for (LONG i = 0; i < g_clockCount; ++i)
		{
			if (g_clocks[i].active && g_clocks[i].hwnd == hwnd)
			{
				// 已经子类化过：只补发安装消息，避免定时器曾经丢失后永远不再刷新。
				index = -2;
				needsTimerInstall = g_clocks[i].timerInstalled == 0;
				break;
			}
			if (!g_clocks[i].active && index < 0)
				index = i;
		}

		if (index == -2 || (index >= 0 && g_clocks[index].relay && oldProc == reinterpret_cast<WNDPROC>(g_clocks[index].relay->entry)))
		{
			// 窗口过程已经是自己的子类化过程：再设一次会让 oldProc 指向自己，转发消息时无限递归。
			ReleaseSRWLockExclusive(&g_clockLock);
			if (needsTimerInstall)
				PostMessageW(hwnd, CLOCKTAP_MSG_INSTALL, 0, 0);
			return;
		}

		if (index < 0 && g_clockCount < CLOCKTAP_MAX_CLOCKS)
			index = g_clockCount++;

		if (index >= 0)
		{
			LegacyClock* clock = &g_clocks[index];
			DeleteClockFonts(clock);
			clock->relay = CreateRelay(reinterpret_cast<void*>(LegacyClockProc), 4);
			if (!clock->relay)
			{
				ReleaseSRWLockExclusive(&g_clockLock);
				return;
			}
			clock->hwnd = hwnd;
			clock->tray = GetParent(hwnd);
			clock->oldProc = oldProc;
			clock->originalWidth = 0;
			clock->currentWidth = 0;
			clock->desiredWidth = 0;
			clock->appliedExtra = 0;
			clock->fontSize = 0;
			clock->dpi = 0;
			clock->fontFamily[0] = L'\0';
			clock->timeHeight = 0;
			clock->dateHeight = 0;
			clock->lineGap = 0;
			clock->timerInstalled = 0;
			clock->hidden = false;
			clock->originallyVisible = IsWindowVisible(hwnd) != FALSE;
			clock->customActive = false;
			clock->layered = false;
			clock->layeredFailed = false;
			clock->originallyLayered = false;
			clock->originalLayeredAttributesValid = false;
			clock->originalLayeredColorKey = 0;
			clock->originalLayeredAlpha = 255;
			clock->originalLayeredFlags = 0;
			clock->active = 1;
		}
		ReleaseSRWLockExclusive(&g_clockLock);

		if (index < 0)
			return;

		RECT rect = {};
		if (GetWindowRect(hwnd, &rect))
		{
			g_clocks[index].originalWidth = rect.right - rect.left;
			g_clocks[index].currentWidth = g_clocks[index].originalWidth;
		}
		g_clocks[index].dpi = GetWindowDpiSafe(hwnd);
		CaptureLegacyLayeredState(&g_clocks[index]);

		SetWindowLongPtrW(hwnd, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(g_clocks[index].relay->entry));
		// 定时器由窗口所属线程安装：这里只投递消息，等待 LegacyClockProc 处理。
		if (!PostMessageW(hwnd, CLOCKTAP_MSG_INSTALL, 0, 0))
		{
			Log(L"LEGACY-INSTALL post failed hwnd=%p err=%lu", hwnd, GetLastError());
			InvalidateRect(hwnd, nullptr, TRUE);
		}
		Log(L"LEGACY-INSTALL hwnd=%p width=%d", hwnd, g_clocks[index].originalWidth);
	}

	void InstallLegacyClockForTaskbar(HWND taskbar)
	{
		if (!taskbar)
			return;

		HWND notify = FindWindowExW(taskbar, nullptr, L"TrayNotifyWnd", nullptr);
		HWND clock = FindWindowExW(notify ? notify : taskbar, nullptr, L"TrayClockWClass", nullptr);
		if (!clock && notify)
			clock = FindWindowExW(taskbar, nullptr, L"TrayClockWClass", nullptr);
		if (notify)
			InstallLegacyTaskbarWindows(taskbar, notify, clock);
		if (clock)
			InstallLegacyClock(clock);
	}

	BOOL CALLBACK EnumSecondaryTaskbars(HWND hwnd, LPARAM)
	{
		wchar_t className[64] = {};
		if (GetClassNameW(hwnd, className, _countof(className)) > 0
			&& wcscmp(className, L"Shell_SecondaryTrayWnd") == 0)
		{
			InstallLegacyClockForTaskbar(hwnd);
		}
		return TRUE;
	}

	void InstallLegacyClocks()
	{
		ClockOpsGuard guard;
		InstallLegacyClockForTaskbar(FindWindowW(L"Shell_TrayWnd", nullptr));
		EnumWindows(&EnumSecondaryTaskbars, 0);
	}

	void UninstallLegacyClocks()
	{
		ClockOpsGuard guard;

		HWND targets[CLOCKTAP_MAX_CLOCKS] = {};
		int count = 0;
		HWND trayTargets[CLOCKTAP_MAX_TRAY_WINDOWS] = {};
		int trayCount = 0;

		AcquireSRWLockExclusive(&g_clockLock);
		for (LONG i = 0; i < g_clockCount && count < CLOCKTAP_MAX_CLOCKS; ++i)
		{
			if (g_clocks[i].active && g_clocks[i].hwnd != nullptr)
				targets[count++] = g_clocks[i].hwnd;
		}
		ReleaseSRWLockExclusive(&g_clockLock);

		AcquireSRWLockExclusive(&g_trayWindowLock);
		for (LONG i = 0; i < g_trayWindowCount && trayCount < CLOCKTAP_MAX_TRAY_WINDOWS; ++i)
		{
			if (g_trayWindows[i].active && g_trayWindows[i].hwnd != nullptr)
				trayTargets[trayCount++] = g_trayWindows[i].hwnd;
		}
		ReleaseSRWLockExclusive(&g_trayWindowLock);

		HWND taskbars[CLOCKTAP_MAX_CLOCKS + 8] = {};
		int taskbarCount = 0;
		for (int i = 0; i < count; ++i)
		{
			HWND root = GetAncestor(targets[i], GA_ROOT);
			if (!root)
				continue;
			bool seen = false;
			for (int j = 0; j < taskbarCount; ++j)
				seen = seen || taskbars[j] == root;
			if (!seen && taskbarCount < _countof(taskbars))
				taskbars[taskbarCount++] = root;
		}
		for (int i = 0; i < trayCount; ++i)
		{
			HWND root = GetAncestor(trayTargets[i], GA_ROOT);
			if (!root)
				continue;
			bool seen = false;
			for (int j = 0; j < taskbarCount; ++j)
				seen = seen || taskbars[j] == root;
			if (!seen && taskbarCount < _countof(taskbars))
				taskbars[taskbarCount++] = root;
		}

		for (int i = 0; i < count; ++i)
		{
			HWND hwnd = targets[i];
			if (!IsWindow(hwnd))
				continue;

			// 卸载也回到窗口所属线程执行：KillTimer、恢复宽度与还原窗口过程都由该线程完成，
			// 避免工作线程直接改窗口状态，也避免卸载与重装在槽位上互相踩踏。
			DWORD_PTR result = 0;
			if (!SendMessageTimeoutW(hwnd, CLOCKTAP_MSG_UNINSTALL, 0, 0,
				SMTO_ABORTIFHUNG | SMTO_BLOCK, 2000, &result))
			{
				Log(L"LEGACY-UNINSTALL timeout hwnd=%p err=%lu", hwnd, GetLastError());
			}
		}

		for (int i = 0; i < trayCount; ++i)
		{
			HWND hwnd = trayTargets[i];
			if (!IsWindow(hwnd))
				continue;
			DWORD_PTR result = 0;
			if (!SendMessageTimeoutW(hwnd, CLOCKTAP_MSG_TRAY_UNINSTALL, 0, 0,
				SMTO_ABORTIFHUNG | SMTO_BLOCK, 2000, &result))
			{
				Log(L"LEGACY-TRAY-UNINSTALL timeout hwnd=%p err=%lu", hwnd, GetLastError());
			}
		}

		for (int i = 0; i < taskbarCount; ++i)
		{
			if (IsWindow(taskbars[i]))
				RelayoutLegacyTaskbar(taskbars[i]);
		}

		Log(L"LEGACY-UNINSTALL count=%d tray=%d", count, trayCount);
	}

	bool HostIsRunning()
	{
		AcquireSRWLockShared(&g_mapLock);
		bool enabled = g_shared && g_shared->enabled != 0;
		LONG version = g_shared ? g_shared->version : 0;
		ReleaseSRWLockShared(&g_mapLock);
		if (version != g_lastVersion)
		{
			g_lastVersion = version;
			g_lastChange = GetTickCount64();
		}

		return enabled && GetTickCount64() - g_lastChange <= 5000;
	}

	void ReleaseCallbacks()
	{
		if (g_timeRelay)
			InterlockedExchangePointer(&g_timeRelay->target, reinterpret_cast<void*>(g_timeFormat));
		if (g_dateRelay)
			InterlockedExchangePointer(&g_dateRelay->target, reinterpret_cast<void*>(g_dateFormat));
		Uninstall();
		bool pending;
		do
		{
			UninstallLegacyClocks();
			pending = false;
			for (LONG i = 0; i < g_clockCount; ++i)
			{
				LegacyClock* clock = &g_clocks[i];
				if (clock->active && !IsWindow(clock->hwnd))
				{
					InterlockedExchangePointer(&clock->relay->target, reinterpret_cast<void*>(clock->oldProc));
					clock->active = 0;
					clock->hwnd = nullptr;
					clock->tray = nullptr;
				}
				pending = pending || clock->active != 0;
			}
			AcquireSRWLockExclusive(&g_trayWindowLock);
			for (LONG i = 0; i < g_trayWindowCount; ++i)
			{
				LegacyTrayWindow* entry = &g_trayWindows[i];
				if (entry->active && !IsWindow(entry->hwnd))
				{
					InterlockedExchangePointer(&entry->relay->target, reinterpret_cast<void*>(entry->oldProc));
					entry->active = 0;
					entry->hwnd = nullptr;
					entry->oldProc = nullptr;
				}
				pending = pending || entry->active != 0;
			}
			ReleaseSRWLockExclusive(&g_trayWindowLock);
			if (pending)
				Sleep(100);
		} while (pending);

		for (;;)
		{
			LONG active = 0;
			for (CallbackRelay* relay = g_relays; relay; relay = relay->next)
				active += relay->active;
			if (active == 0)
				break;
			Sleep(10);
		}

		for (LONG i = 0; i < g_clockCount; ++i)
			DeleteClockFonts(&g_clocks[i]);
		AcquireSRWLockExclusive(&g_mapLock);
		if (g_shared)
			UnmapViewOfFile(g_shared);
		if (g_section)
			CloseHandle(g_section);
		g_shared = nullptr;
		g_section = nullptr;
		ReleaseSRWLockExclusive(&g_mapLock);
	}

	BOOL CALLBACK RefreshTaskbarClock(HWND hwnd, LPARAM)
	{
		wchar_t className[64] = {};
		GetClassNameW(hwnd, className, _countof(className));
		if (wcscmp(className, L"Shell_TrayWnd") == 0 || wcscmp(className, L"Shell_SecondaryTrayWnd") == 0)
			PostMessageW(hwnd, WM_TIMECHANGE, 0, 0);

		return TRUE;
	}

#include "ClockXaml.h"

	DWORD WINAPI Worker(LPVOID)
	{
		for (int attempt = 0; attempt < 100 && !RefreshMapping(); ++attempt)
			Sleep(100);

		bool windows11 = IsWindows11OrGreater();
		InterlockedExchange(&g_isWindows11, windows11 ? 1 : 0);
		if (windows11)
		{
			HMODULE kernel = GetModuleHandleW(L"kernelbase.dll");
			if (!kernel)
				kernel = GetModuleHandleW(L"kernel32.dll");
			g_timeFormat = reinterpret_cast<PFN_GET_TIME_FORMAT_EX>(GetProcAddress(kernel, "GetTimeFormatEx"));
			g_dateFormat = reinterpret_cast<PFN_GET_DATE_FORMAT_EX>(GetProcAddress(kernel, "GetDateFormatEx"));
			if (g_timeFormat && g_dateFormat)
			{
				g_timeRelay = CreateRelay(reinterpret_cast<void*>(HookGetTimeFormatEx), 6, true);
				g_dateRelay = CreateRelay(reinterpret_cast<void*>(HookGetDateFormatEx), 7, true);
			}
			if (!g_timeRelay || !g_dateRelay)
				InterlockedExchange(&g_stop, 1);
			else
				InterlockedExchange(&g_installed, 1);
		}

		ULONGLONG lastScan = 0;
		ULONGLONG lastXaml = 0;
		for (int startup = 0; startup < 10 && !HostIsRunning(); ++startup)
		{
			RefreshMapping();
			Sleep(100);
		}
		while (!g_stop && HostIsRunning())
		{
			if (GetTickCount64() - lastScan >= 3000)
			{
				if (windows11)
					PatchAllModules();
				else
					InstallLegacyClocks();
				if (lastScan == 0)
					EnumWindows(RefreshTaskbarClock, 0);
				lastScan = GetTickCount64();
			}
			if (windows11 && GetTickCount64() - lastXaml >= 1000)
			{
				ClockXaml::Tick();
				lastXaml = GetTickCount64();
			}
			Sleep(100);
		}

		ClockXaml::Stop();
		ReleaseCallbacks();
		EnumWindows(RefreshTaskbarClock, 0);
		Log(L"UNLOADED");
		FreeLibraryAndExitThread(g_module, 0);
	}
}

extern "C" __declspec(dllexport) void RequestClockTapUninstall()
{
	InterlockedExchange(&g_stop, 1);
}

extern "C" STDAPI DllCanUnloadNow()
{
	return S_FALSE;
}

BOOL WINAPI DllMain(HMODULE module, DWORD reason, LPVOID)
{
	if (reason == DLL_PROCESS_ATTACH)
	{
		g_module = module;
		DisableThreadLibraryCalls(module);
		HANDLE thread = CreateThread(nullptr, 0, &Worker, nullptr, 0, nullptr);
		if (!thread)
			return FALSE;
		CloseHandle(thread);
	}
	return TRUE;
}