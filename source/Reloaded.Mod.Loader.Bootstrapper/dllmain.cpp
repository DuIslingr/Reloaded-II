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
bool previousDllDirectoryKnown = false;

// Reloaded Init Functions
DWORD WINAPI load_reloaded_async(LPVOID lpParam);
bool claim_reloaded_loading();
bool preload_setup_info();

void reboot_via_launcher(); // If ReloadedPortable.txt exists in DLL directory.
std::wstring get_arguments_from_command_line(const wchar_t* commandLine);
std::wstring quote_argument(const std::wstring& argument);
bool is_reloaded_already_loaded();
bool is_reloaded_bootstrapper_already_loaded();
void set_reloaded_bootstrapper_already_loaded();
std::wstring get_reloaded_bootstrapper_name();
bool load_reloaded(ReloadedPaths& reloadedPaths);
void report_failure(const char* message, const char* title);
void publish_failure_status(const char* message);
bool try_get_dll_directory(string_t& directory);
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
		previousDllDirectoryKnown = try_get_dll_directory(previousDllDirectory);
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
		// The game keeps running while the dialog is open, so give it its DLL directory back first.
		restore_dll_directory();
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
			restore_dll_directory();
			report_failure(exception.what(), "[Bootstrapper] Failed to Load Reloaded-II");
		}
	}

	restore_dll_directory();
	return 0;
}

/**
 * \brief Gets the directory set with SetDllDirectoryW (empty if none is set). Returns false if it can't be read.
 */
bool try_get_dll_directory(string_t& directory)
{
	// Another thread can set a longer directory between calls, so grow the buffer until it fits.
	DWORD size = MAX_PATH;
	for (int attempt = 0; attempt < 8; attempt++)
	{
		directory.assign(size, L'\0');
		SetLastError(ERROR_SUCCESS);
		const DWORD length = GetDllDirectoryW(size, &directory[0]);
		if (length == 0 && GetLastError() != ERROR_SUCCESS)
			break;

		if (length < size)
		{
			directory.resize(length);
			return true;
		}

		// The return value is the required size, including the terminating null.
		size = length;
	}

	directory.clear();
	return false;
}

/**
 * \brief Puts back the DLL directory that was set before the bootstrapper added its own, unless the game has
 *        changed it in the meantime.
 */
void restore_dll_directory()
{
	// If the previous directory couldn't be read, keep the bootstrapper's directory rather than guess.
	string_t currentDirectory;
	if (addedDllDirectory.empty() || !previousDllDirectoryKnown
		|| !try_get_dll_directory(currentDirectory) || currentDirectory != addedDllDirectory)
		return;

	// An empty result can mean either no directory or SetDllDirectoryW(L""), which removes the current directory
	// from the search order; the two can't be told apart. Restore it as L"" so the current directory stays out of
	// the search order, as it was while the bootstrapper's directory was set, instead of passing null, which would
	// put it back in.
	SetDllDirectoryW(previousDllDirectory.c_str());
	addedDllDirectory.clear();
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

	if (args == nullptr)
		throw std::exception("Failed to read the command line for the portable mode relaunch.");

	// Assemble commandline components.
	std::wstring launchPath = args[0];
	LocalFree(args);

	// The launcher appends these to the game's command line as they are, so pass the game's arguments exactly as
	// they were given (keeping their quoting), not re-joined from the split argv.
	std::wstring arguments = get_arguments_from_command_line(rawCommandLine);

	// The launcher strips quote characters from both ends of option values; keep the game's own quotes off the ends.
	if (!arguments.empty() && arguments.front() == L'"')
		arguments.insert(0, L" ");
	if (!arguments.empty() && arguments.back() == L'"')
		arguments += L" ";

	// Make launcher commandline.
	LoaderConfig config = LoaderConfig();
	std::wstring commandLine = L"\"" + config.get_launcher_path() + L"\" "; // Reloaded Launcher
	commandLine += PARAMETER_LAUNCH + L" \"" + launchPath + L"\" "; // Launch path
	commandLine += PARAMETER_ARGUMENTS + L" " + quote_argument(arguments) + L" "; // Arguments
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
 * \brief Returns everything after the program name in a command line, unchanged.
 *        The program name ends the way CommandLineToArgvW ends argv[0]: at the closing quote if it starts with one,
 *        otherwise at the first space or tab.
 */
std::wstring get_arguments_from_command_line(const wchar_t* commandLine)
{
	const wchar_t* position = commandLine;
	if (*position == L'"')
	{
		position++;
		while (*position != L'\0' && *position != L'"')
			position++;

		if (*position == L'"')
			position++;
	}
	else
	{
		while (*position != L'\0' && *position != L' ' && *position != L'\t')
			position++;
	}

	return std::wstring(position);
}

/**
 * \brief Quotes a value so the standard Windows command line parsing reads it back as one argument, unchanged.
 *        Backslashes are only special before a quote: those runs are doubled and the quote itself is escaped.
 */
std::wstring quote_argument(const std::wstring& argument)
{
	std::wstring quoted = L"\"";
	size_t backslashes = 0;
	for (const wchar_t character : argument)
	{
		if (character == L'\\')
		{
			backslashes++;
			continue;
		}

		if (character == L'"')
			quoted.append(backslashes * 2 + 1, L'\\');
		else
			quoted.append(backslashes, L'\\');

		backslashes = 0;
		quoted += character;
	}

	// Backslashes before the closing quote must be doubled too.
	quoted.append(backslashes * 2, L'\\');
	quoted += L'"';
	return quoted;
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