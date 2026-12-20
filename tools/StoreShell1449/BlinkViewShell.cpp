// Packaged COM only. No HKCU installation, DLL registration or global hooks.
#include "ShellCommon.h"
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Storage.h>

namespace {
using winrt::check_hresult;
using winrt::com_ptr;
using namespace bv;

const std::wstring& executable() {
    static const std::wstring path=[] {
        UINT32 length=0;
        const auto status=GetCurrentPackagePath(&length,nullptr);
        if (status!=ERROR_INSUFFICIENT_BUFFER || length<2) {
            winrt::check_win32(status);
            throw winrt::hresult_error(E_UNEXPECTED);
        }
        std::wstring root(length,0);
        winrt::check_win32(GetCurrentPackagePath(&length,root.data()));
        root.resize(length-1);
        return root + L"\\BlinkView\\BlinkView.exe";
    }();
    return path;
}

bool enabled() {
    // Re-read the marker for every menu and invocation, including when the
    // package surrogate has outlived the viewer's preference dialog.
    static const std::wstring marker=[] {
        auto folder=winrt::Windows::Storage::ApplicationData::Current().LocalCacheFolder();
        return std::wstring(folder.Path().c_str()) + L"\\BlinkView\\ExplorerMenu.enabled";
    }();
    const DWORD attrs=GetFileAttributesW(marker.c_str());
    return attrs!=INVALID_FILE_ATTRIBUTES &&
           !(attrs & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT));
}

struct Command : winrt::implements<Command,IExplorerCommand,IObjectWithSite,winrt::non_agile> {
private:
    const bool background;
    com_ptr<IUnknown> site;

    // Use the context menu's own folder view, never the active window or CWD.
    com_ptr<IShellItem> siteFolder() const {
        if (!site) throw winrt::hresult_invalid_argument();
        com_ptr<IFolderView> view;
        check_hresult(IUnknown_QueryService(site.get(),SID_SFolderView,IID_PPV_ARGS(view.put())));
        com_ptr<IPersistFolder2> folder;
        check_hresult(view->GetFolder(IID_PPV_ARGS(folder.put())));
        PIDLIST_ABSOLUTE raw=nullptr;
        const HRESULT hr=folder->GetCurFolder(&raw);
        TaskMem<ITEMIDLIST_ABSOLUTE> id(raw);
        check_hresult(hr);
        if (!id) throw winrt::hresult_invalid_argument();
        com_ptr<IShellItem> item;
        check_hresult(SHCreateItemFromIDList(id.get(),IID_PPV_ARGS(item.put())));
        return item;
    }

    HRESULT arguments(IShellItemArray* items, bool slow, std::wstring& args) const {
        if (!enabled()) return E_ACCESSDENIED;
        DWORD count=0;
        if (items) check_hresult(items->GetCount(&count));
        if (background ? count>1 : !count) return E_INVALIDARG;
        if (!slow && (count!=1 || background)) return E_PENDING;
        args=L"--explorer --";
        const size_t overhead=executable().size()+4; // quoted program, space and NUL
        for (DWORD i=0; i<(count ? count : 1); ++i) {
            com_ptr<IShellItem> item;
            if (count) check_hresult(items->GetItemAt(i,item.put()));
            else item=siteFolder();
            if (!item) return E_INVALIDARG;
            PWSTR raw=nullptr;
            const HRESULT hr=item->GetDisplayName(SIGDN_FILESYSPATH,&raw);
            TaskMem<wchar_t> name(raw);
            check_hresult(hr);
            if (!name || !absolute(name.get())) return E_INVALIDARG;
            // For an ordinary supported file no extra attributes or network
            // read are needed. Reject virtual archive folders and shortcuts.
            if (background || !supported(name.get())) {
                if (!slow) return E_PENDING;
                SFGAOF flags{};
                const SFGAOF folder=SFGAO_FOLDER|SFGAO_FILESYSTEM;
                const SFGAOF mask=folder|SFGAO_STREAM|SFGAO_LINK;
                check_hresult(item->GetAttributes(mask,&flags));
                if ((flags&mask)!=folder) return E_INVALIDARG;
            }
            append(args,name.get());
            if (args.size()+overhead>32767) return HRESULT_FROM_WIN32(ERROR_FILENAME_EXCED_RANGE);
        }
        return S_OK;
    }

public:
    explicit Command(bool fromBackground) noexcept : background(fromBackground) {}
    IFACEMETHODIMP SetSite(IUnknown* value) noexcept override {
        site.copy_from(value);
        return S_OK;
    }
    IFACEMETHODIMP GetSite(REFIID iid, void** value) noexcept override {
        if (!value) return E_POINTER;
        *value=nullptr;
        return site ? site->QueryInterface(iid,value) : E_FAIL;
    }
    IFACEMETHODIMP GetTitle(IShellItemArray*, PWSTR* title) noexcept override {
        return title ? SHStrDupW(L"BlinkView",title) : E_POINTER;
    }
    IFACEMETHODIMP GetIcon(IShellItemArray*, PWSTR* icon) noexcept override {
        if (!icon) return E_POINTER;
        *icon=nullptr;
        try { return SHStrDupW((executable()+L",0").c_str(),icon); }
        catch (...) { return winrt::to_hresult(); }
    }
    IFACEMETHODIMP GetToolTip(IShellItemArray*, PWSTR* tooltip) noexcept override {
        if (tooltip) *tooltip=nullptr;
        return E_NOTIMPL;
    }
    IFACEMETHODIMP GetCanonicalName(GUID* value) noexcept override {
        if (!value) return E_POINTER;
        *value=background ? Background : Selection;
        return S_OK;
    }
    IFACEMETHODIMP GetState(IShellItemArray* items, BOOL slow, EXPCMDSTATE* state) noexcept override {
        if (!state) return E_POINTER;
        *state=ECS_HIDDEN;
        try {
            std::wstring args;
            const auto hr=arguments(items,slow!=FALSE,args);
            if (hr==E_PENDING) return hr;
            if (hr==S_OK) *state=ECS_ENABLED;
            return S_OK;
        } catch (...) { return winrt::to_hresult(); }
    }
    IFACEMETHODIMP Invoke(IShellItemArray* items, IBindCtx*) noexcept override {
        try {
            std::wstring args;
            const auto hr=arguments(items,true,args);
            if (hr!=S_OK) return hr;
            wchar_t family[PACKAGE_FAMILY_NAME_MAX_LENGTH+1]{};
            UINT32 length=ARRAYSIZE(family);
            winrt::check_win32(GetCurrentPackageFamilyName(&length,family));
            const auto app=std::wstring(family)+L"!BlinkView";
            com_ptr<IApplicationActivationManager> activation;
            check_hresult(CoCreateInstance(CLSID_ApplicationActivationManager,nullptr,
                                            CLSCTX_LOCAL_SERVER,IID_PPV_ARGS(activation.put())));
            DWORD pid=0;
            return activation->ActivateApplication(app.c_str(),args.c_str(),AO_NONE,&pid);
        } catch (...) { return winrt::to_hresult(); }
    }
    IFACEMETHODIMP GetFlags(EXPCMDFLAGS* flags) noexcept override {
        if (!flags) return E_POINTER;
        *flags=ECF_DEFAULT;
        return S_OK;
    }
    IFACEMETHODIMP EnumSubCommands(IEnumExplorerCommand** child) noexcept override {
        if (child) *child=nullptr;
        return E_NOTIMPL;
    }
};

struct Factory : winrt::implements<Factory,IClassFactory> {
    const bool background;
public:
    explicit Factory(bool value) noexcept : background(value) {}
    IFACEMETHODIMP CreateInstance(IUnknown* outer, REFIID iid, void** object) noexcept override {
        if (!object) return E_POINTER;
        *object=nullptr;
        if (outer) return CLASS_E_NOAGGREGATION;
        try { return winrt::make<Command>(background)->QueryInterface(iid,object); }
        catch (...) { return winrt::to_hresult(); }
    }
    IFACEMETHODIMP LockServer(BOOL lock) noexcept override {
        if (lock) ++winrt::get_module_lock();
        else --winrt::get_module_lock();
        return S_OK;
    }
};
}

extern "C" __declspec(dllexport) HRESULT __stdcall DllCanUnloadNow() {
    if (winrt::get_module_lock()) return S_FALSE;
    winrt::clear_factory_cache();
    return S_OK;
}
extern "C" __declspec(dllexport) HRESULT __stdcall DllGetClassObject(REFCLSID id, REFIID iid, void** out) {
    if (!out) return E_POINTER;
    *out=nullptr;
    if (id!=bv::Selection && id!=bv::Background) return CLASS_E_CLASSNOTAVAILABLE;
    try { return winrt::make<Factory>(id==bv::Background)->QueryInterface(iid,out); }
    catch (...) { return winrt::to_hresult(); }
}
