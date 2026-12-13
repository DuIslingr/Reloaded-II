// dllmain.cpp : Defines the entry point for the DLL application.
#include "pch.h"
#include <iostream>
#include <fstream>
#include "Shlobj_core.h"
#include "ReloadedPaths.h"
#include "CoreCLR.hpp"
#include "nlohmann/json.hpp"

#include <locale>
#include <codecvt>
#include <string>
#include "Utilities.h"
#include "LoaderConfig.h"
#include <shellapi.h>
#include <sstream>
#include "EntryPointParameter.h"

using json = nlohmann::json;

// Constants
static string_t PORTABLE_MODE_FILE	= L"ReloadedPortable.txt";
const string_t PARAMETER_LAUNCH		= L"--launch";
const string_t PARAMETER_ARGUMENTS	= L"--arguments";
const string_t PARAMETER_KILL		= L"--kill";

// Global Variables
CoreCLR* CLR;
HMODULE thisProcessModule;
ReloadedPaths paths;
HANDLE initializeThreadHandle;
HANDLE bootstrapperMemoryMappedFileHandle;
HANDLE failureStatusMappedFileHandle;
EntryPointParameters entryPointParameters;
string_t addedDllDirectory;
string_t previousDllDirectory;

// Reloaded Init Functions
DWORD WINAPI load_reloaded_async(LPVOID lpParam);
bool claim_reloaded_loading();
bool preload_setup_info();

void reboot_via_launcher(); // If ReloadedPortable.txt exists in DLL directory.
bool is_reloaded_already_loaded();
bool is_reloaded_bootstrapper_already_loaded();
void set_reloaded_bootstrapper_already_loaded();
std::wstring get_reloaded_bootstrapper_name();
bool load_reloaded(ReloadedPaths& reloadedPaths);
void report_failure(const char* message, const char* title);
void publish_failure_status(const char* message);
string_t get_dll_directory();
void restore_dll_directory();

/* Entry point */
BOOL APIENTRY DllMain(HMODULE hModule, DWORD  ul_reason_for_call, LPVOID lpReserved)
{
    switch (ul_reason_for_call)
    {
		case DLL_PROCESS_ATTACH:
			// Keep this minimal: it runs under the loader lock. Config, portable-mode relaunch and error dialogs
			// happen on the initialisation thread, which starts once the loader lock is released.
			thisProcessModule = hModule;
			if (claim_reloaded_loading())
			{
				initializeThreadHandle = CreateThread(nullptr, 0, &load_reloaded_async, 0, 0, nullptr);
				if (initializeThreadHandle == nullptr)
					publish_failure_status("[Bootstrapper] Failed to start the Reloaded-II initialisation thread.");
			}
			break;

		case DLL_THREAD_ATTACH:
		case DLL_THREAD_DETACH:
			break;

		case DLL_PROCESS_DETACH:
			// Unloading mod loader not supported.
			CloseHandle(bootstrapperMemoryMappedFileHandle);
			break;
    }
    return TRUE;
}

/**
 * \brief Returns true if this bootstrapper should load Reloaded, and marks the process so other copies don't.
 *        Called from DllMain; DllMain calls are serialised by the loader lock, so check and mark can't interleave.
 */
bool claim_reloaded_loading()
{
	try
	{
		// Only the first bootstrapper in the process may load Reloaded. Another copy (e.g. an ASI copy plus launcher
		// injection) has created the bootstrapper mapping; a loader started some other way has created the server mapping.
		if (!is_reloaded_already_loaded() && !is_reloaded_bootstrapper_already_loaded())
		{
			/* Set bootstrapper loaded flag. */
			set_reloaded_bootstrapper_already_loaded();
			return true;
		}
	}
	catch (std::exception&)
	{
		// Exceptions must not escape DllMain.
	}

	return false;
}

bool preload_setup_info()
{
	try
	{
		/* Reboot via launcher if in portable mode. */
		auto dllDirectory = Utilities::get_current_directory(thisProcessModule);
		if (Utilities::file_exists(dllDirectory + L"\\" + PORTABLE_MODE_FILE))
			reboot_via_launcher();

		/* Add current directory to list of DLL paths while Reloaded starts. SetDllDirectoryW replaces any directory
		   the game set, so remember it and put it back afterwards (see restore_dll_directory). */
		previousDllDirectory = get_dll_directory();
		if (SetDllDirectoryW(dllDirectory.c_str()))
			addedDllDirectory = dllDirectory;

		/* Find Reloaded */
		LoaderConfig config = LoaderConfig();

		/* Load Reloaded */
		paths = config.get_loader_paths();
		return true;
	}
	catch (std::exception& exception)
	{
		report_failure(exception.what(), "[Bootstrapper] Failed to Prepare Reloaded-II Loading");
	}

	return false;
}

DWORD WINAPI load_reloaded_async(LPVOID lpParam)
{
	if (preload_setup_info())
	{
		// An exception escaping this thread would terminate the game without telling anyone why.
		try
		{
			load_reloaded(paths);
		}
		catch (std::exception& exception)
		{
			report_failure(exception.what(), "[Bootstrapper] Failed to Load Reloaded-II");
		}
	}

	restore_dll_directory();
	return 0;
}

/**
 * \brief Returns the directory set with SetDllDirectoryW, or an empty string if none is set.
 */
string_t get_dll_directory()
{
	const DWORD size = GetDllDirectoryW(0, nullptr);
	if (size == 0)
		return string_t();

	string_t directory(size, L'\0');
	const DWORD length = GetDllDirectoryW(size, &directory[0]);
	directory.resize(length < size ? length : 0);
	return directory;
}

/**
 * \brief Puts back the DLL directory that was set before the bootstrapper added its own, unless the game has
 *        changed it in the meantime.
 */
void restore_dll_directory()
{
	if (addedDllDirectory.empty() || get_dll_directory() != addedDllDirectory)
		return;

	// A null directory restores the default search order.
	SetDllDirectoryW(previousDllDirectory.empty() ? nullptr : previousDllDirectory.c_str());
}

/**
 * \brief Publishes a failed status in the loader's shared state, then shows the error.
 *        The launcher waits on that state while the game is suspended; without it, a failure before the
 *        .NET loader starts leaves the launcher waiting until the user cancels.
 *        Layout must match ReloadedLoaderState in Reloaded.Mod.Loader.IPC/ReloadedMappedFile.cs.
 */
void report_failure(const char* message, const char* title)
{
	std::cerr << message << std::endl;
	publish_failure_status(message);
	MessageBoxA(nullptr, message, title, MB_OK);
}

/**
 * \brief Publishes a failed status in the loader's shared state without showing anything, so it is safe in DllMain.
 */
void publish_failure_status(const char* message)
{
	constexpr DWORD allocationSize = 4096;
	constexpr size_t isInitializedOffset = 4, protocolVersionOffset = 8, statusOffset = 12;
	constexpr size_t failureLengthOffset = 16, failureTextOffset = 32, maximumFailureCharacters = 512;
	constexpr int protocolVersion = 1, statusFailed = 3;

	const std::wstring name = L"Reloaded-Mod-Loader-Server-PID-" + std::to_wstring(GetCurrentProcessId());
	HANDLE mapping = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, allocationSize, name.c_str());
	if (mapping != nullptr)
	{
		auto view = static_cast<char*>(MapViewOfFile(mapping, FILE_MAP_ALL_ACCESS, 0, 0, allocationSize));
		if (view != nullptr)
		{
			// A zero length makes the launcher show its generic failure text.
			std::wstring text;
			const int required = MultiByteToWideChar(CP_ACP, 0, message, -1, nullptr, 0);
			if (required > 1)
			{
				text.resize(required);
				MultiByteToWideChar(CP_ACP, 0, message, -1, &text[0], required);
				const size_t characters = static_cast<size_t>(required - 1);
				text.resize(characters < maximumFailureCharacters ? characters : maximumFailureCharacters);
			}
			const int length = static_cast<int>(text.size());

			// Same order as the managed writer: text, then length, then status.
			*reinterpret_cast<int*>(view + isInitializedOffset) = 0;
			memcpy(view + failureTextOffset, text.c_str(), length * sizeof(wchar_t));
			*reinterpret_cast<int*>(view + failureLengthOffset) = length;
			*reinterpret_cast<int*>(view + protocolVersionOffset) = protocolVersion;
			MemoryBarrier();
			*reinterpret_cast<volatile int*>(view + statusOffset) = statusFailed;
			UnmapViewOfFile(view);
		}

		// Keep the mapping alive for the process lifetime so the launcher can read it.
		failureStatusMappedFileHandle = mapping;
	}
}

/**
 * \brief Reboots the application through the use of the launcher.
 */
void reboot_via_launcher()
{
	// Output
	int numArgs;
	LPWSTR* args = nullptr;

	// Get Command Line
	LPWSTR rawCommandLine = GetCommandLineW();
	args = CommandLineToArgvW(rawCommandLine, &numArgs);

	// Assemble commandline components.
	std::wstring launchPath = args[0];
	std::wstring arguments;

	for (int x = 1; x < numArgs; x++)
	{
		arguments += L" ";
		arguments += args[x];
	}

	// Make launcher commandline.
	LoaderConfig config = LoaderConfig();
	std::wstring commandLine = L"\"" + config.get_launcher_path() + L"\" "; // Reloaded Launcher
	commandLine += PARAMETER_LAUNCH + L" \"" + launchPath + L"\" "; // Launch path
	commandLine += PARAMETER_ARGUMENTS + L" \"" + arguments + L"\" "; // Arguments
	commandLine += PARAMETER_KILL + L" \"" + std::to_wstring(GetCurrentProcessId()) + L"\" "; // Kill this process.

	// Launch launcher.
	STARTUPINFOW si;
	PROCESS_INFORMATION pi;

	ZeroMemory(&si, sizeof(si));
	si.cb = sizeof(si);
	ZeroMemory(&pi, sizeof(pi));

	if (CreateProcessW(nullptr, (LPWSTR) commandLine.c_str(), nullptr, nullptr, false, DETACHED_PROCESS, nullptr, nullptr, &si, &pi))
	{
		CloseHandle(pi.hProcess);
		CloseHandle(pi.hThread);
	}
}

/**
 * \brief Loads the Reloaded Mod Loader into the current process given a set of paths.
 * \param reloadedPaths The paths to Reloaded components.
 * \return false if failed to load Reloaded, true otherwise./
 */
bool load_reloaded(ReloadedPaths& reloadedPaths)
{
	int success = 0;
	CLR = new CoreCLR(&success);

	if (!success)
		throw std::exception("Failed to load the `hostfxr` library. Did you copy nethost.dll?");

	// Load runtime and execute our method.
	if (!CLR->load_runtime(reloadedPaths.runtimeConfigPath))
		throw std::exception("Failed to load .NET Core Runtime");

	const string_t typeName = L"Reloaded.Mod.Loader.EntryPoint, Reloaded.Mod.Loader";
	const string_t methodName = L"Initialize";
	component_entry_point_fn initialize = nullptr;

	if (!CLR->load_assembly_and_get_function_pointer(reloadedPaths.dllPath.c_str(), typeName.c_str(), methodName.c_str(),
		nullptr, nullptr, (void**) &initialize))
	{
		throw std::exception("Failed to load .NET assembly.");
	}

	// Set path to current dll
	const string_t dllPath = Utilities::get_module_path(thisProcessModule);
	entryPointParameters.dll_path = new wchar_t[dllPath.size() + 1];
	wcscpy_s(entryPointParameters.dll_path, dllPath.size() + 1, dllPath.c_str());
	initialize(&entryPointParameters, sizeof(EntryPointParameters));
	return true;
}

/**
 * \brief Returns true if Reloaded is already loaded, else false.
 */
bool is_reloaded_already_loaded()
{
	const std::wstring memoryMappedFileName = L"Reloaded-Mod-Loader-Server-PID-" + std::to_wstring(GetCurrentProcessId());
	const HANDLE hMapFile = OpenFileMappingW(FILE_MAP_ALL_ACCESS, FALSE, memoryMappedFileName.c_str());

	const bool loaded = (hMapFile != nullptr);
	if (hMapFile != nullptr)
		CloseHandle(hMapFile);
	
	return loaded;
}

/**
 * \brief Returns true if Reloaded is already loaded, else false.
 */
bool is_reloaded_bootstrapper_already_loaded()
{
	const std::wstring memoryMappedFileName = get_reloaded_bootstrapper_name();
	const HANDLE hMapFile = OpenFileMappingW(FILE_MAP_ALL_ACCESS, FALSE, memoryMappedFileName.c_str());

	const bool loaded = (hMapFile != nullptr);
	if (hMapFile != nullptr)
		CloseHandle(hMapFile);

	return loaded;
}

/**
 * \brief Returns true if Reloaded is already loaded, else false.
 */
void set_reloaded_bootstrapper_already_loaded()
{
	const std::wstring memoryMappedFileName = get_reloaded_bootstrapper_name();
	bootstrapperMemoryMappedFileHandle = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, 4, memoryMappedFileName.c_str());
}

/**
 * \brief Returns the name of the memory mapped file for the Reloaded Bootstrapper.
 */
std::wstring get_reloaded_bootstrapper_name()
{
	return L"Reloaded-Mod-Loader-Bootstrapper-PID-" + std::to_wstring(GetCurrentProcessId());
}

/* Exports for different mod loaders. */
struct ModInfoDummy
{
	int version;
	char padding[256];
};

extern "C"
{
	// Note: MainMemory's Mod Loaders have inconsistent entry points (some having helper functions, some not). Not exporting proper defs.
	__declspec(dllexport) ModInfoDummy MainMemoryModInfo = { 1 };

	// Entry point for Ultimate ASI Loader, to allow waiting for Reloaded II creation thread to terminate.
	__declspec(dllexport) void InitializeASI()
	{
		std::cout << "[Reloaded II Bootstrapper] Ultimate ASI Loader Entrypoint Hit" << std::endl;
		entryPointParameters.flags |= LoadedExternally;
		WaitForSingleObject(initializeThreadHandle, INFINITE);
	}
}