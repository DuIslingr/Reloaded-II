#include "pch.h"
#include "Utilities.h"
#include <fstream>

bool Utilities::file_exists(string_t file_path)
{
	std::ifstream file_stream;
	file_stream.open(file_path);
	return file_stream.good();
}

string_t Utilities::get_module_path(HMODULE hModule)
{
	// GetModuleFileNameW truncates silently when the buffer is too small (it returns the buffer size),
	// so grow the buffer until the whole path fits. Windows paths are at most 32767 characters.
	constexpr DWORD maximumPathCharacters = 32768;
	for (DWORD bufferSize = MAX_PATH; ; bufferSize *= 2)
	{
		if (bufferSize > maximumPathCharacters)
			bufferSize = maximumPathCharacters;

		string_t path(bufferSize, L'\0');
		const DWORD length = GetModuleFileNameW(hModule, &path[0], bufferSize);
		if (length == 0)
			throw std::exception("Failed to obtain the path of the Reloaded bootstrapper DLL.");

		if (length < bufferSize)
		{
			path.resize(length);
			return path;
		}

		if (bufferSize == maximumPathCharacters)
			throw std::exception("The path of the Reloaded bootstrapper DLL is too long.");
	}
}

string_t Utilities::get_current_directory(HMODULE hModule)
{
	return get_directory_name(get_module_path(hModule));
}

string_t Utilities::get_directory_name(string_t filePath)
{
	auto pos = filePath.find_last_of('\\');
	filePath = filePath.substr(0, pos + 1);
	return filePath;
}
