// Off-desktop COM client for the hosted Windows MSIX lab. Never registered.
#include "ShellCommon.h"
#include <wrl/client.h>
#include <cstdio>
#include <vector>

namespace {
using Microsoft::WRL::ComPtr;
using namespace bv;
int fail(const wchar_t* stage, HRESULT hr) {
    fwprintf(stderr,L"FAIL ShellProbe %ls hr=0x%08lX\n",stage,static_cast<unsigned long>(hr));
    return 1;
}
bool onHost(const wchar_t* key,const wchar_t* value) {
    wchar_t buffer[128]{};
    const DWORD n=GetEnvironmentVariableW(key,buffer,ARRAYSIZE(buffer));
    return n && n<ARRAYSIZE(buffer) && wcscmp(buffer,value)==0;
}

int verifyProcess(const wchar_t* id,const wchar_t* fullName) {
    const DWORD pid=wcstoul(id,nullptr,10);
    HANDLE p=OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION,FALSE,pid);
    if (!p) return fail(L"OpenProcess",HRESULT_FROM_WIN32(GetLastError()));
    wchar_t name[PACKAGE_FULL_NAME_MAX_LENGTH+1]{};
    UINT32 size=ARRAYSIZE(name);
    const LONG code=GetPackageFullName(p,&size,name);
    CloseHandle(p);
    if (code || wcscmp(name,fullName)!=0) return fail(L"GetPackageFullName",code ? HRESULT_FROM_WIN32(code) : E_FAIL);
    wprintf(L"PASS shell PID=%lu identity=%ls\n",pid,name);
    return 0;
}

int paths() {
    if (!supported(L"example.CbZ") || !supported(L"example.KEPUB") || supported(L"a.zip") ||
        supported(L"a.png.cmd")) return fail(L"suffix",E_FAIL);
    for (auto s : {L"--append",L"\\relative",L"D:local.jpg",L"D:\\..\\b.png",
                   L"D:\\a.bmp:foo",L"D:\\a\" --append \"b.png",L"\\\\.\\x",L"\\\\server",
                   L"C:\\a.jpg\n--append",L"shell:Desktop"})
        if (absolute(s)) return fail(L"invalid path",E_FAIL);
    std::wstring args=L"BlinkView --explorer --";
    const wchar_t* examples[]={L"C:\\",L"\\\\server\\share\\",L"D:\\--new-window & 100% name.jpg"};
    for (auto s : examples) {
        if (!absolute(s)) return fail(L"file path",E_FAIL);
        append(args,s);
    }
    int count=0;
    auto argv=CommandLineToArgvW(args.c_str(),&count);
    bool ok=argv && count==6 && !wcscmp(argv[1],L"--explorer") && !wcscmp(argv[2],L"--");
    for (int i=0;i<3 && ok;++i) ok=!wcscmp(argv[i+3],examples[i]);
    if (argv) LocalFree(argv);
    if (!ok) return fail(L"literal command",E_FAIL);
    wprintf(L"PASS absolute paths, switches, suffixes, root escaping and UNC quoting\n");
    return 0;
}

int run(int argc, wchar_t** argv) {
    const std::wstring mode=argv[1];
    if (mode==L"paths") return paths();
    if (mode==L"verify" && argc==4) return verifyProcess(argv[2],argv[3]);
    const bool background=mode==L"background" || mode==L"wrong-background";
    const bool hidden=mode==L"off" || mode==L"reject" || mode==L"wrong-background";
    if (!hidden && !background && mode!=L"open") return 2;
    const CLSID& id=background ? Background : Selection;
    ComPtr<IExplorerCommand> cmd;
    HRESULT hr=CoCreateInstance(id,nullptr,CLSCTX_LOCAL_SERVER,IID_PPV_ARGS(&cmd));
    if (FAILED(hr)) return fail(background ? L"CoCreateInstance background" : L"CoCreateInstance selection",hr);
    GUID actual{};
    hr=cmd->GetCanonicalName(&actual);
    if (FAILED(hr) || actual!=id) return fail(L"GetCanonicalName",hr);

    std::vector<TaskMem<ITEMIDLIST_ABSOLUTE>> owned;
    std::vector<PCIDLIST_ABSOLUTE> ids;
    for (int i=2;i<argc;++i) {
        if (!absolute(argv[i])) return fail(L"path",E_INVALIDARG);
        PIDLIST_ABSOLUTE raw=nullptr;
        hr=SHParseDisplayName(argv[i],nullptr,&raw,0,nullptr);
        owned.emplace_back(raw);
        if (FAILED(hr) || !raw) return fail(L"SHParseDisplayName",hr);
        ids.push_back(raw);
    }
    ComPtr<IShellItemArray> items;
    if (!ids.empty()) {
        hr=SHCreateShellItemArrayFromIDLists(static_cast<UINT>(ids.size()),ids.data(),&items);
        if (FAILED(hr)) return fail(L"SHCreateShellItemArrayFromIDLists",hr);
    }
    EXPCMDSTATE state=ECS_DISABLED;
    hr=cmd->GetState(items.Get(),FALSE,&state);
    if (hr==E_PENDING) hr=cmd->GetState(items.Get(),TRUE,&state);
    wprintf(L"P5b shell %ls count=%d GetState=0x%08lX state=%lu\n",
        mode.c_str(),argc-2,static_cast<unsigned long>(hr),static_cast<unsigned long>(state));
    if (hr!=S_OK || state!=(hidden?ECS_HIDDEN:ECS_ENABLED)) return fail(L"GetState",hr);
    if (!hidden) {
        PWSTR title=nullptr, icon=nullptr;
        hr=cmd->GetTitle(items.Get(),&title);
        TaskMem<wchar_t> t(title);
        if (hr!=S_OK || !title || wcscmp(title,L"BlinkView")) return fail(L"GetTitle",hr);
        hr=cmd->GetIcon(items.Get(),&icon);
        TaskMem<wchar_t> i(icon);
        if (hr!=S_OK || !icon || !wcsstr(icon,L"\\BlinkView\\BlinkView.exe,0")) return fail(L"GetIcon",hr);
        wprintf(L"P5b icon=%ls\n",icon);
    }
    hr=cmd->Invoke(items.Get(),nullptr);
    wprintf(L"P5b shell Invoke=0x%08lX\n",static_cast<unsigned long>(hr));
    if (hidden ? (mode==L"off" ? hr!=E_ACCESSDENIED : SUCCEEDED(hr)) : hr!=S_OK)
        return fail(L"Invoke",hr);
    return 0;
}
}

int wmain(int argc,wchar_t** argv) {
    if (argc<2 || !onHost(L"GITHUB_ACTIONS",L"true") ||
        !onHost(L"RUNNER_ENVIRONMENT",L"github-hosted") ||
        !onHost(L"GITHUB_REPOSITORY_ID",L"1502487875") ||
        !onHost(L"GITHUB_REF",L"refs/heads/codex/msix-lab-1449")) return 2;
    HRESULT hr=CoInitializeEx(nullptr,COINIT_APARTMENTTHREADED);
    if (FAILED(hr)) return fail(L"CoInitializeEx",hr);
    const int result=run(argc,argv);
    CoUninitialize();
    return result;
}
