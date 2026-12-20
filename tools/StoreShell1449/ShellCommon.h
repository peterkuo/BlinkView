#pragma once
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <unknwn.h>
#include <shellapi.h>
#include <shlobj.h>
#include <shlwapi.h>
#include <shlguid.h>
#include <appmodel.h>
#include <string>
#include <string_view>
#include <memory>

namespace bv {
inline constexpr CLSID Selection = {0x01a29237,0xedfc,0x7fd9,{0x87,0x31,0x9c,0x4c,0x87,0x5b,0x0d,0x19}};
inline constexpr CLSID Background = {0x01a29237,0xee1b,0x7876,{0xbf,0x50,0xdd,0x62,0x42,0x03,0xd0,0x4d}};
struct FreeTask { void operator()(void* p) const noexcept { CoTaskMemFree(p); } };
template<class T> using TaskMem = std::unique_ptr<T, FreeTask>;

// Same 32 associations as WindowsIntegration.DefaultFormats. Deliberately
// independent of the user's directory enumeration filter and generic archives.
inline bool supported(std::wstring_view path) noexcept {
    constexpr const wchar_t* types[] = {
        L".jpg",L".jpeg",L".jfif",L".jpe",L".png",L".heic",L".heif",L".hif",L".avif",
        L".webp",L".bmp",L".tif",L".tiff",L".gif",L".dng",L".cr3",L".cr2",L".nef",
        L".arw",L".raf",L".orf",L".rw2",L".cbz",L".cbr",L".cb7",L".cbt",L".cbc",
        L".pdf",L".epub",L".kepub",L".mobi",L".azw3"
    };
    const auto dot = path.find_last_of(L'.');
    if (dot == path.npos || path.size() - dot > 6) return false;
    for (auto type : types)
        if (CompareStringOrdinal(path.data()+dot, static_cast<int>(path.size()-dot),
                                 type, -1, TRUE) == CSTR_EQUAL) return true;
    return false;
}

// Accept shell filesystem paths only. No shell expansion, virtual namespace,
// device names or alternate streams. Never pass a partly validated selection.
inline bool absolute(std::wstring_view s) noexcept {
    if (s.size() < 3 || s.size() >= 32767) return false;
    const bool drive = ((s[0] >= L'A' && s[0] <= L'Z') || (s[0] >= L'a' && s[0] <= L'z'))
        && s[1] == L':' && s[2] == L'\\';
    if (!drive && (s.substr(0,2)!=L"\\\\" || s[2]==L'\\')) return false;
    if (s.find_first_of(L"\"/:*?<>|", drive ? 2 : 0) != s.npos) return false;
    for (auto c : s) if (c < 32) return false;
    size_t start = drive ? 3 : 2;
    unsigned fields = 0;
    while (start < s.size()) {
        const size_t end = s.find(L'\\',start);
        const auto part = s.substr(start,end-start);
        if (part.empty() || part.back()==L'.' || part.back()==L' ') return false;
        ++fields;
        if (end == s.npos) break;
        start = end + 1;
    }
    return drive || fields >= 2;
}
inline void append(std::wstring& args, std::wstring_view path) {
    args += L" \"";
    args.append(path);
    // The last separator of "X:\" must not escape the closing quote.
    if (path.back()==L'\\') args += L'\\';
    args += L'"';
}
}
