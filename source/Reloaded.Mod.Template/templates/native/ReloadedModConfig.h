/*
    ReloadedModConfig.h

    Single header helper for Reloaded-II native (C/C++) mods with configuration.
    Drop this file next to your sources, include it, and define the entry macro
    in exactly one source file:

        #include "ReloadedModConfig.h"

        void mod_start()
        {
            auto& config = reloaded::config();
            bool enabled = config.get_bool("EnableThing", true);
            int volume   = (int)config.get_int("Volume", 100);
        }

        RELOADED_MOD_CONFIG_IMPL(mod_start)

    The macro exports ReloadedStartEx, which the mod loader calls with the mod's
    directories before anything else. reloaded::config() then reads the values
    written by the launcher from  <user config folder>/<your values file>.json,
    falling back to the defaults declared in your ConfigSchema.json.

    Requires C++17 or newer. Windows only. No external dependencies.
*/

#ifndef RELOADED_MOD_CONFIG_H
#define RELOADED_MOD_CONFIG_H

#include <windows.h>

// The loader API takes UTF-8 strings, however MSVC encodes narrow string literals in the 
// system code page (unless told otherwise), we can force literal encoding to UTF-8 as a workaround.
#if defined(_MSC_VER) && !defined(__clang__)
    #pragma execution_character_set("utf-8")
#endif

#include <atomic>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <functional>
#include <iterator>
#include <map>
#include <mutex>
#include <optional>
#include <string>
#include <thread>
#include <utility>
#include <vector>

#if defined(__cpp_lib_to_chars) && __cpp_lib_to_chars >= 201611L
    #include <charconv>
#else
    #include <locale.h>
#endif

#ifndef RELOADED_MOD_CONFIG_DEFAULT_FILE
#define RELOADED_MOD_CONFIG_DEFAULT_FILE L"Config.json"
#endif

namespace reloaded
{
    /*
        ---------------
        Small JSON tree
        ---------------
    */
    class Json
    {
    public:
        enum class Type { Null, Bool, Number, String, Array, Object };

        Type type = Type::Null;
        bool boolean = false;
        double number = 0.0;
        std::string text;
        std::vector<Json> items;
        std::vector<std::pair<std::string, Json>> members;

        const Json* find(const char* key) const
        {
            if (type != Type::Object)
                return nullptr;

            for (const auto& member : members)
            {
                if (member.first == key)
                    return &member.second;
            }

            return nullptr;
        }

        // Parses a UTF-8 JSON document.
        static std::optional<Json> parse(const std::string& utf8)
        {
            size_t pos = 0;
            Json result;
            if (!parse_value(utf8, pos, result, 0) || !skip_ws(utf8, pos) || pos != utf8.size())
                return std::nullopt;

            return result;
        }

        // Parses a UTF-8 (or ASCII) JSON file.
        static std::optional<Json> parse_file(const std::wstring& path)
        {
            std::string utf8;
            if (!read_all_text(path, utf8))
                return std::nullopt;

            return parse(utf8);
        }

    private:
        static bool read_all_text(const std::wstring& path, std::string& out)
        {
            HANDLE file = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
            if (file == INVALID_HANDLE_VALUE)
                return false;

            out.clear();
            char buffer[8192];
            DWORD read = 0;
            bool success = true;
            while (true)
            {
                // Only a successful zero-byte read means end of file; a failed read leaves a partial document.
                if (!ReadFile(file, buffer, sizeof(buffer), &read, nullptr))
                {
                    success = false;
                    break;
                }

                if (read == 0)
                    break;

                out.append(buffer, read);
            }

            CloseHandle(file);
            return success;
        }

        static bool skip_ws(const std::string& s, size_t& pos)
        {
            while (pos < s.size() && (s[pos] == ' ' || s[pos] == '\t' || s[pos] == '\r' || s[pos] == '\n'))
                pos++;
            return true;
        }

        // Deeper documents are rejected rather than risking the stack; config files are nowhere near this.
        static constexpr int max_depth = 64;

        static bool parse_value(const std::string& s, size_t& pos, Json& out, int depth)
        {
            if (!skip_ws(s, pos) || pos >= s.size())
                return false;

            char c = s[pos];
            if ((c == '{' || c == '[') && depth >= max_depth)
                return false;
            if (c == '{')
                return parse_object(s, pos, out, depth + 1);
            if (c == '[')
                return parse_array(s, pos, out, depth + 1);
            if (c == '"')
            {
                out.type = Type::String;
                return parse_string(s, pos, out.text);
            }
            if (c == 't' || c == 'f')
                return parse_bool(s, pos, out);
            if (c == 'n')
                return parse_null(s, pos, out);

            return parse_number(s, pos, out);
        }

        static bool parse_object(const std::string& s, size_t& pos, Json& out, int depth)
        {
            out.type = Type::Object;
            pos++; // consume '{'
            if (!skip_ws(s, pos))
                return false;
            if (pos < s.size() && s[pos] == '}')
            {
                pos++;
                return true;
            }

            while (true)
            {
                if (!skip_ws(s, pos) || pos >= s.size() || s[pos] != '"')
                    return false;

                std::string key;
                if (!parse_string(s, pos, key))
                    return false;

                if (!skip_ws(s, pos) || pos >= s.size() || s[pos] != ':')
                    return false;
                pos++;

                Json value;
                if (!parse_value(s, pos, value, depth))
                    return false;

                out.members.emplace_back(std::move(key), std::move(value));
                if (!skip_ws(s, pos))
                    return false;

                if (pos >= s.size())
                    return false;

                if (s[pos] == ',')
                {
                    pos++;
                    continue;
                }

                if (s[pos] == '}')
                {
                    pos++;
                    return true;
                }

                return false;
            }
        }

        static bool parse_array(const std::string& s, size_t& pos, Json& out, int depth)
        {
            out.type = Type::Array;
            pos++; // consume '['
            if (!skip_ws(s, pos))
                return false;
            if (pos < s.size() && s[pos] == ']')
            {
                pos++;
                return true;
            }

            while (true)
            {
                Json value;
                if (!parse_value(s, pos, value, depth))
                    return false;

                out.items.push_back(std::move(value));
                if (!skip_ws(s, pos))
                    return false;

                if (pos >= s.size())
                    return false;

                if (s[pos] == ',')
                {
                    pos++;
                    continue;
                }

                if (s[pos] == ']')
                {
                    pos++;
                    return true;
                }

                return false;
            }
        }

        static bool parse_string(const std::string& s, size_t& pos, std::string& out)
        {
            pos++; // consume '"'
            out.clear();
            while (pos < s.size())
            {
                unsigned char c = (unsigned char)s[pos];
                if (c == '"')
                {
                    pos++;
                    return true;
                }

                if (c == '\\')
                {
                    pos++;
                    if (pos >= s.size())
                        return false;

                    char escape = s[pos++];
                    switch (escape)
                    {
                    case '"':  out += '"';  break;
                    case '\\': out += '\\'; break;
                    case '/':  out += '/';  break;
                    case 'b':  out += '\b'; break;
                    case 'f':  out += '\f'; break;
                    case 'n':  out += '\n'; break;
                    case 'r':  out += '\r'; break;
                    case 't':  out += '\t'; break;
                    case 'u':
                    {
                        if (pos + 4 > s.size())
                            return false;

                        unsigned code = 0;
                        for (int x = 0; x < 4; x++)
                        {
                            char hex = s[pos + x];
                            code <<= 4;
                            if (hex >= '0' && hex <= '9') code |= (unsigned)(hex - '0');
                            else if (hex >= 'a' && hex <= 'f') code |= (unsigned)(hex - 'a' + 10);
                            else if (hex >= 'A' && hex <= 'F') code |= (unsigned)(hex - 'A' + 10);
                            else return false;
                        }
                        pos += 4;

                        // Surrogate pair support.
                        if (code >= 0xD800 && code <= 0xDBFF && pos + 6 <= s.size() && s[pos] == '\\' && s[pos + 1] == 'u')
                        {
                            unsigned low = 0;
                            bool valid = true;
                            for (int x = 0; x < 4; x++)
                            {
                                char hex = s[pos + 2 + x];
                                low <<= 4;
                                if (hex >= '0' && hex <= '9') low |= (unsigned)(hex - '0');
                                else if (hex >= 'a' && hex <= 'f') low |= (unsigned)(hex - 'a' + 10);
                                else if (hex >= 'A' && hex <= 'F') low |= (unsigned)(hex - 'A' + 10);
                                else { valid = false; break; }
                            }

                            if (valid && low >= 0xDC00 && low <= 0xDFFF)
                            {
                                code = 0x10000 + ((code - 0xD800) << 10) + (low - 0xDC00);
                                pos += 6;
                            }
                        }

                        append_utf8(out, code);
                        break;
                    }
                    default:
                        return false;
                    }

                    continue;
                }

                // JSON requires control characters inside strings to be escaped.
                if (c < 0x20)
                    return false;

                out += (char)c;
                pos++;
            }

            return false;
        }

        static bool parse_bool(const std::string& s, size_t& pos, Json& out)
        {
            if (s.compare(pos, 4, "true") == 0)
            {
                out.type = Type::Bool;
                out.boolean = true;
                pos += 4;
                return true;
            }

            if (s.compare(pos, 5, "false") == 0)
            {
                out.type = Type::Bool;
                out.boolean = false;
                pos += 5;
                return true;
            }

            return false;
        }

        static bool parse_null(const std::string& s, size_t& pos, Json& out)
        {
            if (s.compare(pos, 4, "null") == 0)
            {
                out.type = Type::Null;
                pos += 4;
                return true;
            }

            return false;
        }

        // Length of the JSON number at 'pos' (-?(0|[1-9][0-9]*)(.[0-9]+)?([eE][+-]?[0-9]+)?), or 0 if there is none.
        // The converters below also accept forms JSON does not, such as 01, inf, nan or hex.
        static size_t json_number_length(const std::string& s, size_t pos)
        {
            size_t end = pos;
            auto is_digit = [&](size_t at) { return at < s.size() && s[at] >= '0' && s[at] <= '9'; };

            if (end < s.size() && s[end] == '-')
                end++;

            if (!is_digit(end))
                return 0;

            if (s[end] == '0')
                end++;
            else
                while (is_digit(end))
                    end++;

            if (end < s.size() && s[end] == '.')
            {
                end++;
                if (!is_digit(end))
                    return 0;
                while (is_digit(end))
                    end++;
            }

            if (end < s.size() && (s[end] == 'e' || s[end] == 'E'))
            {
                end++;
                if (end < s.size() && (s[end] == '+' || s[end] == '-'))
                    end++;
                if (!is_digit(end))
                    return 0;
                while (is_digit(end))
                    end++;
            }

            return end - pos;
        }

        static bool parse_number(const std::string& s, size_t& pos, Json& out)
        {
            size_t length = json_number_length(s, pos);
            if (length == 0)
                return false;

            const char* start = s.data() + pos;
            const char* limit = start + length;
            double value = 0.0;

#if defined(__cpp_lib_to_chars) && __cpp_lib_to_chars >= 201611L
            auto result = std::from_chars(start, limit, value);
            if ((result.ec != std::errc() && result.ec != std::errc::result_out_of_range) || result.ptr != limit)
                return false;
#else
            static _locale_t c_locale = _create_locale(LC_NUMERIC, "C");
            std::string number(start, length);
            char* end = nullptr;
            value = _strtod_l(number.c_str(), &end, c_locale);
            if (end != number.c_str() + length)
                return false;
#endif

            pos += length;

            out.type = Type::Number;
            out.number = value;
            return true;
        }

        static void append_utf8(std::string& out, unsigned code)
        {
            if (code <= 0x7F)
            {
                out += (char)code;
            }
            else if (code <= 0x7FF)
            {
                out += (char)(0xC0 | (code >> 6));
                out += (char)(0x80 | (code & 0x3F));
            }
            else if (code <= 0xFFFF)
            {
                out += (char)(0xE0 | (code >> 12));
                out += (char)(0x80 | ((code >> 6) & 0x3F));
                out += (char)(0x80 | (code & 0x3F));
            }
            else
            {
                out += (char)(0xF0 | (code >> 18));
                out += (char)(0x80 | ((code >> 12) & 0x3F));
                out += (char)(0x80 | ((code >> 6) & 0x3F));
                out += (char)(0x80 | (code & 0x3F));
            }
        }
    };

    /*
        ----------------
        String utilities
        ----------------
    */
    inline std::string utf16_to_utf8(const wchar_t* text)
    {
        if (text == nullptr || text[0] == L'\0')
            return std::string();

        int size = WideCharToMultiByte(CP_UTF8, 0, text, -1, nullptr, 0, nullptr, nullptr);
        if (size <= 1)
            return std::string();

        std::string result((size_t)size - 1, '\0');
        WideCharToMultiByte(CP_UTF8, 0, text, -1, result.data(), size, nullptr, nullptr);
        return result;
    }

    inline std::wstring utf8_to_utf16(const std::string& text)
    {
        if (text.empty())
            return std::wstring();

        int size = MultiByteToWideChar(CP_UTF8, 0, text.c_str(), (int)text.size(), nullptr, 0);
        if (size <= 0)
            return std::wstring();

        std::wstring result((size_t)size, L'\0');
        MultiByteToWideChar(CP_UTF8, 0, text.c_str(), (int)text.size(), result.data(), size);
        return result;
    }

    inline std::wstring directory_of(const std::wstring& path)
    {
        size_t separator = path.find_last_of(L"\\/");
        if (separator == std::wstring::npos)
            return std::wstring();

        std::wstring directory = path.substr(0, separator);
        if (!directory.empty() && directory.back() != L'\\' && directory.back() != L'/')
            directory += L'\\';

        return directory;
    }

    // The loader hands us folders with no trailing slash, the paths built from them need one.
    inline std::wstring with_trailing_separator(const std::wstring& path)
    {
        if (path.empty() || path.back() == L'\\' || path.back() == L'/')
            return path;

        return path + L'\\';
    }

    // Folder containing the DLL (or EXE) this code was compiled into.
    inline const std::wstring& this_module_directory()
    {
        // Initialised once; C++ makes concurrent first calls wait for it.
        static const std::wstring directory = []()
        {
            HMODULE module = nullptr;
            GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, (LPCWSTR)&this_module_directory, &module);

            wchar_t path[MAX_PATH * 4];
            DWORD length = GetModuleFileNameW(module, path, (DWORD)std::size(path));
            return directory_of(std::wstring(path, length));
        }();

        return directory;
    }

    /*
        ---------------------
        Mod startup information
        ---------------------
    */
    struct ReloadedLoaderApi;

    struct NativeModInfo
    {
        std::wstring mod_directory;    // Folder with the mod's own files (ConfigSchema.json, ...).
        std::wstring config_directory; // Folder where the launcher writes user settings.
        std::string mod_id;
        ReloadedLoaderApi* loader = nullptr; 

        // Bumped whenever start info is stored, so paths resolved before then are resolved again.
        std::atomic<unsigned int> generation{ 0 };
    };

    // Filled by the ReloadedStartEx export; safe to read after mod start.
    inline NativeModInfo& native_mod_info()
    {
        static NativeModInfo info;
        return info;
    }

    /*
        ------------------------
        ReloadedStartEx contract
        ------------------------
    */
    // Version of ReloadedStartInfo filled in by the loader.
    #define RELOADED_START_INFO_VERSION 1

    // Wrapper around the loader's IModLoader interface, handed to native mods.
    // New functions are only valid when api_version
    // is high enough, so it stays a stable contract.
    // The returned strings are UTF-16 and belong to the loader, the memory does not
    // come from your CRT, so give them back to free_string once you are done.
    struct ReloadedLoaderApi
    {
        unsigned int api_version;

        // We use cdecl since the loader hands out cdecl pointers and a
        // mod built with /Gz would otherwise read them as stdcall on 32 bit.
        void (__cdecl *load_mod)(const char* mod_id);
        void (__cdecl *unload_mod)(const char* mod_id);
        void (__cdecl *suspend_mod)(const char* mod_id);
        void (__cdecl *resume_mod)(const char* mod_id);
        wchar_t* (__cdecl *get_directory_for_mod)(const char* mod_id);
        wchar_t* (__cdecl *get_mod_config_directory)(const char* mod_id);
        void (__cdecl *write)(const char* text);
        void (__cdecl *write_async)(const char* text);
        void (__cdecl *write_line)(const char* text);
        void (__cdecl *write_line_async)(const char* text);
        void (__cdecl *free_string)(wchar_t* value);
    };

    // Handed to ReloadedStartEx as a pointer, so the layout can grow over time.
    // Fields are only valid when api_version is high enough; existing fields
    // never move or change meaning, keeping the export a stable contract.
    struct ReloadedStartInfo
    {
        unsigned int api_version;

        // Folder with the mod's own files (ConfigSchema.json, ...).
        const wchar_t* mod_directory;

        // Folder where the launcher stores the user settings.
        const wchar_t* user_config_directory;

        // Id of the mod being started, UTF-8.
        const char* mod_id;

        // The loader API wrapper, valid for the lifetime of the mod.
        ReloadedLoaderApi* loader;
    };

    // Copies what the loader passed into native_mod_info().
    // The start info strings are only valid during the ReloadedStartEx call, so they are duplicated.
    inline void store_start_info(const ReloadedStartInfo* info)
    {
        if (info == nullptr || info->api_version < 1)
            return;

        auto& stored = native_mod_info();
        if (info->mod_directory != nullptr)
            stored.mod_directory = info->mod_directory;

        if (info->user_config_directory != nullptr)
            stored.config_directory = info->user_config_directory;

        if (info->mod_id != nullptr)
            stored.mod_id = info->mod_id; // already UTF-8, matching the loader API.

        stored.loader = info->loader;
        stored.generation.fetch_add(1, std::memory_order_acq_rel);
    }

    // The loader API wrapper handed to this mod, or null on older loaders.
    inline ReloadedLoaderApi* loader()
    {
        return native_mod_info().loader;
    }

    // Writes to the Reloaded log when the loader API is available.

    inline void write(const char* text)
    {
        ReloadedLoaderApi* api = loader();
        if (api != nullptr && api->api_version >= 1 && api->write != nullptr)
            api->write(text);
    }

    inline void write_async(const char* text)
    {
        ReloadedLoaderApi* api = loader();
        if (api != nullptr && api->write_async != nullptr)
            api->write_async(text);
    }

    inline void write_line(const char* text)
    {
        ReloadedLoaderApi* api = loader();
        if (api != nullptr && api->api_version >= 1 && api->write_line != nullptr)
            api->write_line(text);
    }

    inline void write_line_async(const char* text)
    {
        ReloadedLoaderApi* api = loader();
        if (api != nullptr && api->write_line_async != nullptr)
            api->write_line_async(text);
    }

    // Give a string from the loader API back to the loader, it allocated it and
    // is the only one that can free it.
    inline void free_string(wchar_t* value)
    {
        ReloadedLoaderApi* api = loader();
        if (value != nullptr && api != nullptr && api->api_version >= 1 && api->free_string != nullptr)
            api->free_string(value);
    }

    /*
        -----------
        ModConfig
        -----------
    */
    class ModConfig
    {
    public:
        explicit ModConfig(std::wstring values_file = RELOADED_MOD_CONFIG_DEFAULT_FILE)
            : _values_file(std::move(values_file)) {
        }

        // Directory of the mod itself.
        std::wstring mod_directory() const
        {
            resolve_paths();
            std::lock_guard<std::recursive_mutex> guard(_lock);
            return _mod_directory;
        }

        // Directory where the launcher stores the values file.
        std::wstring config_directory() const
        {
            resolve_paths();
            std::lock_guard<std::recursive_mutex> guard(_lock);
            return _config_directory;
        }

        // Full path of the values file.
        std::wstring values_path() const
        {
            resolve_paths();
            std::lock_guard<std::recursive_mutex> guard(_lock);
            return _config_directory + _values_file;
        }

        // Full path of the schema file.
        std::wstring schema_path() const
        {
            resolve_paths();
            std::lock_guard<std::recursive_mutex> guard(_lock);
            return _mod_directory + L"ConfigSchema.json";
        }

        // Reads the schema defaults and the current values from disk.
        bool load()
        {
            resolve_paths();

            // One load at a time, so an older read can never be committed after a newer one.
            std::lock_guard<std::mutex> load_guard(_load_lock);

            // Take the write time before reading: if the file is saved while we read, the stored
            // time is older than the file and changed_on_disk() reports it.
            std::wstring path = values_path();
            FILETIME write_time = {};
            bool has_write_time = get_write_time(path, write_time);

            // Parse outside the lock; the file reads are the slow part.
            auto schema = Json::parse_file(schema_path());
            auto values = Json::parse_file(path);

            std::lock_guard<std::recursive_mutex> guard(_lock);
            if (schema)
                parse_defaults(*schema);

            if (!values)
                return false;

            _values = std::move(*values);
            if (has_write_time)
                _write_time = write_time;
            return true;
        }

        // True when the values file changed on disk since the last load.
        bool changed_on_disk() const
        {
            std::lock_guard<std::recursive_mutex> guard(_lock);
            WIN32_FILE_ATTRIBUTE_DATA data;
            if (!GetFileAttributesExW(values_path().c_str(), GetFileExInfoStandard, &data))
                return false;

            return CompareFileTime(&data.ftLastWriteTime, &_write_time) != 0;
        }

        // Starts a thread that reloads the config and calls the callback when the
        // values file changes. The OS wakes the thread, no polling involved.
        // Keep the returned thread. On unload, call stop_watching() and join it.
        // Dropping it on the floor while it still runs kills the process.
        // The destructor also waits for watchers to finish, as they use this object.
        [[nodiscard]] std::thread watch(const std::function<void(ModConfig&)>& callback)
        {

            HANDLE stop_event = GetOrCreateStopEvent();
            if (_stop_requested.load(std::memory_order_acquire) || stop_event == nullptr)
                return std::thread([]() {}); // already stopped so hand back a finished thread

            HANDLE done_event = CreateEventW(nullptr, TRUE, FALSE, nullptr);
            HANDLE started_event = CreateEventW(nullptr, TRUE, FALSE, nullptr);
            if (done_event == nullptr || started_event == nullptr)
            {
                if (done_event != nullptr) CloseHandle(done_event);
                if (started_event != nullptr) CloseHandle(started_event);
                return std::thread([]() {});
            }

            // The thread hands back a handle to itself (std::thread::native_handle is not a Win32
            // handle everywhere), so we wait for it to start. Don't call watch() from DllMain.
            HANDLE thread_handle = nullptr;
            std::thread thread([this, callback, stop_event, done_event, started_event, &thread_handle]()
                {
                    DuplicateHandle(GetCurrentProcess(), GetCurrentThread(), GetCurrentProcess(), &thread_handle, SYNCHRONIZE, FALSE, 0);
                    SetEvent(started_event);

                    WatchThread(callback, stop_event);
                    SetEvent(done_event); // Last use of this object by the thread.
                });

            WaitForSingleObject(started_event, INFINITE);
            CloseHandle(started_event);

            std::lock_guard<std::recursive_mutex> guard(_lock);
            _watchers.push_back({ done_event, thread_handle });
            return thread;
        }

        // Wakes up any threads started by watch(); they exit soon after.
        void stop_watching()
        {
            _stop_requested.store(true, std::memory_order_release);

            HANDLE stop_event = _stop_event.load(std::memory_order_acquire);
            if (stop_event != nullptr)
                SetEvent(stop_event);
        }

        ~ModConfig()
        {
            stop_watching();

            // Watchers use this object and the stop event, so wait until they are done with both.
            // A watcher counts as done once it signals so, or once its thread is gone (at process exit
            // the OS ends threads before static destructors run, so they never signal).
            for (const auto& watcher : _watchers)
            {
                HANDLE handles[2] = { watcher.done_event, watcher.thread };
                WaitForMultipleObjects(watcher.thread != nullptr ? 2 : 1, handles, FALSE, INFINITE);
                CloseHandle(watcher.done_event);
                if (watcher.thread != nullptr)
                    CloseHandle(watcher.thread);
            }

            HANDLE stop_event = _stop_event.load(std::memory_order_acquire);
            if (stop_event != nullptr)
                CloseHandle(stop_event);
        }

        /*
            -------
            Getters
            -------
            Look up a property by name; missing or invalid values fall back to
            the schema default, then to the fallback argument.
        */

        bool has(const char* name) const
        {
            std::lock_guard<std::recursive_mutex> guard(_lock);
            const Json* value = find_value(name);
            return value != nullptr;
        }

        bool get_bool(const char* name, bool fallback) const
        {
            std::lock_guard<std::recursive_mutex> guard(_lock);
            const Json* value = find_value(name);
            if (value != nullptr && value->type == Json::Type::Bool)
                return value->boolean;

            const Json* def = find_default(name);
            if (def != nullptr && def->type == Json::Type::Bool)
                return def->boolean;

            return fallback;
        }

        long long get_int(const char* name, long long fallback) const
        {
            std::lock_guard<std::recursive_mutex> guard(_lock);
            const Json* value = find_value(name);
            if (value != nullptr && value->type == Json::Type::Number && fits_long_long(value->number))
                return (long long)value->number;

            const Json* def = find_default(name);
            if (def != nullptr && def->type == Json::Type::Number && fits_long_long(def->number))
                return (long long)def->number;

            return fallback;
        }

        double get_float(const char* name, double fallback) const
        {
            std::lock_guard<std::recursive_mutex> guard(_lock);
            const Json* value = find_value(name);
            if (value != nullptr && value->type == Json::Type::Number)
                return value->number;

            const Json* def = find_default(name);
            if (def != nullptr && def->type == Json::Type::Number)
                return def->number;

            return fallback;
        }

        // Strings and enums are stored as UTF-8; enums return the member name.
        std::string get_string(const char* name, const char* fallback = "") const
        {
            std::lock_guard<std::recursive_mutex> guard(_lock);
            const Json* value = find_value(name);
            if (value != nullptr && value->type == Json::Type::String)
                return value->text;

            const Json* def = find_default(name);
            if (def != nullptr && def->type == Json::Type::String)
                return def->text;

            return fallback != nullptr ? fallback : "";
        }

        std::wstring get_wstring(const char* name, const wchar_t* fallback = L"") const
        {
            std::lock_guard<std::recursive_mutex> guard(_lock);
            const Json* value = find_value(name);
            if (value != nullptr && value->type == Json::Type::String)
                return utf8_to_utf16(value->text);

            const Json* def = find_default(name);
            if (def != nullptr && def->type == Json::Type::String)
                return utf8_to_utf16(def->text);

            return fallback != nullptr ? fallback : L"";
        }

        // Returns the index of the enum member in 'members' (order matches ConfigSchema.json),
        // or 'fallback' when the value is missing or unknown.
        int get_enum(const char* name, const char* const* members, int member_count, int fallback) const
        {
            // An unknown saved member falls back to the schema default before the fallback argument.
            std::lock_guard<std::recursive_mutex> guard(_lock);
            for (const Json* value : { find_value(name), find_default(name) })
            {
                if (value == nullptr || value->type != Json::Type::String)
                    continue;

                for (int x = 0; x < member_count; x++)
                {
                    if (value->text == members[x])
                        return x;
                }
            }

            return fallback;
        }

    private:
        struct Watcher
        {
            HANDLE done_event;
            HANDLE thread;
        };

        std::wstring _values_file;

        // Path cache filled on first use by the (const) getters.
        mutable std::wstring _mod_directory;
        mutable std::wstring _config_directory;
        mutable bool _paths_resolved = false;
        mutable unsigned int _paths_generation = 0;

        Json _values;
        Json _schema_defaults;
        FILETIME _write_time = {};
        std::atomic<HANDLE> _stop_event{ nullptr };
        std::atomic_bool _stop_requested{ false };
        std::vector<Watcher> _watchers;

        mutable std::recursive_mutex _lock;
        std::mutex _load_lock;

        static bool fits_long_long(double value)
        {
            // Also false for NaN.
            return value >= -9223372036854775808.0 && value < 9223372036854775808.0;
        }

        static bool get_write_time(const std::wstring& path, FILETIME& time)
        {
            WIN32_FILE_ATTRIBUTE_DATA data;
            if (!GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &data))
                return false;

            time = data.ftLastWriteTime;
            return true;
        }

        void resolve_paths() const
        {
            std::lock_guard<std::recursive_mutex> guard(_lock);
            const NativeModInfo& info = native_mod_info();

            // Paths resolved before the loader stored the start info (e.g. from DllMain) are
            // only the DLL-folder fallback, so resolve again once it has.
            unsigned int generation = info.generation.load(std::memory_order_acquire);
            if (_paths_resolved && _paths_generation == generation)
                return;

            _mod_directory.clear();
            _config_directory.clear();

            if (info.loader != nullptr && info.loader->api_version >= 1 && !info.mod_id.empty())
            {
                wchar_t* mod_directory = info.loader->get_directory_for_mod(info.mod_id.c_str());
                wchar_t* config_directory = info.loader->get_mod_config_directory(info.mod_id.c_str());

                if (mod_directory != nullptr)
                {
                    _mod_directory = with_trailing_separator(mod_directory);
                    free_string(mod_directory);
                }

                if (config_directory != nullptr)
                {
                    _config_directory = with_trailing_separator(config_directory);
                    free_string(config_directory);
                }
            }

            // Fallback: the folders copied into the start info.
            if (_mod_directory.empty() && !info.mod_directory.empty())
            {
                _mod_directory = with_trailing_separator(info.mod_directory);
                _config_directory = with_trailing_separator(info.config_directory.empty() ? info.mod_directory : info.config_directory);
            }

            // Last attempt, loaded by another injector: assume the values live next to the DLL.
            if (_mod_directory.empty())
            {
                const std::wstring& dll_directory = this_module_directory();
                _mod_directory = dll_directory;
                _config_directory = dll_directory;
            }

            if (_config_directory.empty())
                _config_directory = _mod_directory;

            _paths_resolved = true;
            _paths_generation = generation;
        }

        const Json* find_value(const char* name) const
        {
            return _values.find(name);
        }

        // Body of the thread started by watch(), waits on OS change notifications.
        void WatchThread(const std::function<void(ModConfig&)>& callback, HANDLE stop_event)
        {
            std::wstring directory = config_directory();
            std::wstring file_name = _values_file;

            HANDLE directory_handle = CreateFileW(directory.c_str(), FILE_LIST_DIRECTORY, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OVERLAPPED, nullptr);
            
            if (directory_handle == INVALID_HANDLE_VALUE)
                return;

            HANDLE change_event = CreateEventW(nullptr, TRUE, FALSE, nullptr); // manual reset
            
            if (change_event == nullptr)
            {
                CloseHandle(directory_handle);
                return;
            }

            OVERLAPPED overlapped = {};
            unsigned char buffer[64 * 1024];
            const DWORD filter = FILE_NOTIFY_CHANGE_FILE_NAME | FILE_NOTIFY_CHANGE_LAST_WRITE | FILE_NOTIFY_CHANGE_SIZE;

            // Reloads and notifies when the file differs from what was last loaded. Used where
            // notifications may have been missed: before the first watch and after an overflow.
            auto reconcile = [&]()
            {
                if (!_stop_requested.load(std::memory_order_acquire) && changed_on_disk() && load())
                    callback(*this);
            };

            bool first_round = true;
            while (true)
            {
                ResetEvent(change_event);
                overlapped = {};
                overlapped.hEvent = change_event;

                if (!ReadDirectoryChangesW(directory_handle, buffer, sizeof(buffer), FALSE, filter, nullptr, &overlapped, nullptr))
                    break;

                // A save between the startup load and the watch being set up is not reported; check now.
                if (first_round)
                {
                    first_round = false;
                    reconcile();
                }

                // Stop comes first so it wins when both are signalled.
                HANDLE handles[2] = { stop_event, change_event };
                DWORD wait = WaitForMultipleObjects(2, handles, FALSE, INFINITE);
                if (wait != WAIT_OBJECT_0 + 1 || _stop_requested.load(std::memory_order_acquire))
                {
                    // Stopped, or something went wrong with the wait itself.
                    CancelIoEx(directory_handle, &overlapped);
                    DWORD unused = 0;
                    GetOverlappedResult(directory_handle, &overlapped, &unused, TRUE);
                    break;
                }

                DWORD transferred = 0;
                if (!GetOverlappedResult(directory_handle, &overlapped, &transferred, FALSE))
                    break;

                if (transferred <= 0)
                {
                    // Buffer overflowed with too many changes; the details are lost, so compare the file.
                    Sleep(50);
                    reconcile();
                    continue;
                }

                if (!IsValuesFileNotification(buffer, transferred, file_name.c_str()))
                    continue;

                // Give the writer a moment to finish, then load
                // a partially written file is simply read again on the next event.
                Sleep(50);
                if (_stop_requested.load(std::memory_order_acquire))
                    break;

                // Only report a change when the new values were actually loaded.
                if (load())
                    callback(*this);
            }

            CloseHandle(change_event);
            CloseHandle(directory_handle);
        }


        static bool IsValuesFileNotification(void* buffer, DWORD size, const wchar_t* file_name)
        {
            auto* record = (FILE_NOTIFY_INFORMATION*)buffer;
            while (true)
            {
                std::wstring changed(record->FileName, record->FileNameLength / sizeof(wchar_t));
                bool is_our_file = _wcsicmp(changed.c_str(), file_name) == 0;
                bool is_content = record->Action == FILE_ACTION_ADDED || record->Action == FILE_ACTION_MODIFIED || record->Action == FILE_ACTION_RENAMED_NEW_NAME;
                if (is_our_file && is_content)
                    return true;

                if (record->NextEntryOffset == 0)
                    return false;

                record = (FILE_NOTIFY_INFORMATION*)((BYTE*)record + record->NextEntryOffset);
            }
        }

        HANDLE GetOrCreateStopEvent()
        {
            HANDLE existing = _stop_event.load(std::memory_order_acquire);
            if (existing != nullptr)
                return existing;

            HANDLE created = CreateEventW(nullptr, TRUE, FALSE, nullptr);
            
            if (created == nullptr)
                return nullptr;

            HANDLE expected = nullptr;
            if (!_stop_event.compare_exchange_strong(expected, created))
            {
                CloseHandle(created); // Close if a thread race is happening
                return expected;
            }

            return created;
        }

        const Json* find_default(const char* name) const
        {
            return _schema_defaults.find(name);
        }

        // Pulls the defaults of the matching configuration out of the schema.
        void parse_defaults(const Json& schema)
        {
            _schema_defaults = Json();
            _schema_defaults.type = Json::Type::Object;

            const Json* configurations = schema.find("Configurations");
            if (configurations == nullptr || configurations->type != Json::Type::Array)
                return;

            std::string file_name = utf16_to_utf8(_values_file.c_str());
            const Json* selected = nullptr;
            for (const Json& configuration : configurations->items)
            {
                const Json* name = configuration.find("FileName");
                if (name == nullptr || name->text != file_name)
                    continue;

                selected = &configuration;
                break;
            }

            if (selected == nullptr && !configurations->items.empty())
                selected = &configurations->items[0]; // First config is the default one.

            if (selected == nullptr)
                return;

            const Json* properties = selected->find("Properties");
            if (properties == nullptr || properties->type != Json::Type::Array)
                return;

            for (const Json& property : properties->items)
            {
                const Json* name = property.find("Name");
                const Json* value = property.find("DefaultValue");
                if (name == nullptr || value == nullptr)
                    continue;

                _schema_defaults.members.emplace_back(name->text, *value);
            }
        }
    };

    // The config instance used by RELOADED_MOD_CONFIG_IMPL.
    inline ModConfig& config()
    {
        static ModConfig instance;
        return instance;
    }
}

/*
    Implement this macro in exactly one source file of the mod.
    FN is a function 'void FN()' called on start, with directories known and config loaded.
*/
#define RELOADED_MOD_CONFIG_IMPL(FN)                                                                      \
    extern "C" __declspec(dllexport) void __cdecl ReloadedStartEx(const reloaded::ReloadedStartInfo* info) \
    {                                                                                                     \
        reloaded::store_start_info(info);                                                                 \
        reloaded::config().load();                                                                        \
        FN();                                                                                             \
    }

// Same as above but without a start callback, for mods driven by DllMain or other entry points.
#define RELOADED_MOD_CONFIG_IMPL_NO_START()                                                               \
    extern "C" __declspec(dllexport) void __cdecl ReloadedStartEx(const reloaded::ReloadedStartInfo* info) \
    {                                                                                                     \
        reloaded::store_start_info(info);                                                                 \
        reloaded::config().load();                                                                        \
    }

#endif // RELOADED_MOD_CONFIG_H
