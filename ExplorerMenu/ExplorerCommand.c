#ifndef _WIN32_WINNT
#define _WIN32_WINNT 0x0A00
#endif
#define COBJMACROS
#define CINTERFACE
#define CONST_VTABLE
#define UNICODE
#define _UNICODE
#include <windows.h>
#include <shobjidl.h>
#include <shlobj.h>
#include <wchar.h>
#include <string.h>
#include <appmodel.h>
#ifndef PACKAGE_FAMILY_NAME_MAX_LENGTH
#define PACKAGE_FAMILY_NAME_MAX_LENGTH 64 // appmodel.h (Windows SDK); missing from the MinGW headers Zig ships.
#endif
#define LONG_PATH_CHARS 32768 // Longest path of the Windows wide-character API with its NUL (Maximum Path Length Limitation).
#include "ExplorerCommands.g.h"
#include "ExplorerFailure.h"

/* Registered product COM class. This DLL never opens a provider, database, credential,
   or recursively enumerates a directory. The signed application revalidates every action. */
static const GUID command_class = EXPLORER_CLASS;
static HINSTANCE module;
static LONG live_objects, server_locks;
typedef struct Command { IExplorerCommand iface; LONG references; unsigned index; } Command;
typedef struct Commands { IEnumExplorerCommand iface; LONG references; unsigned next; } Commands;
typedef struct Factory { IClassFactory iface; LONG references; } Factory;
static HRESULT make_command(unsigned index, IExplorerCommand **output);
static HRESULT make_enumerator(unsigned next, IEnumExplorerCommand **output);
static HRESULT copy_text(const WCHAR *text, LPWSTR *output) {
    if (!output) return E_POINTER;
    *output = NULL;
    size_t length = wcslen(text) + 1;
    *output = CoTaskMemAlloc(length * sizeof(WCHAR));
    if (!*output) return E_OUTOFMEMORY;
    memcpy(*output, text, length * sizeof(WCHAR));
    return S_OK;
}
static BOOL ordinary_path(const WCHAR *path) {
    size_t length = wcslen(path);
    if (length < 3 || !((path[0] >= L'A' && path[0] <= L'Z') ||
        (path[0] >= L'a' && path[0] <= L'z')) || path[1] != L':' || path[2] != L'\\') return FALSE;
    for (size_t i = 2; i < length; ++i)
        if (path[i] < L' ' || path[i] == L'"' || path[i] == L':' || path[i] == L'/') return FALSE;
    return TRUE;
}
static HRESULT selected_path(IShellItemArray *items, LPWSTR *path) {
    if (!path) return E_POINTER;
    *path = NULL;
    if (!items) return E_INVALIDARG;
    DWORD count = 0;
    HRESULT hr = IShellItemArray_GetCount(items, &count);
    if (FAILED(hr) || count != 1) return E_INVALIDARG;
    IShellItem *item = NULL;
    hr = IShellItemArray_GetItemAt(items, 0, &item);
    if (SUCCEEDED(hr)) {
        hr = IShellItem_GetDisplayName(item, SIGDN_FILESYSPATH, path);
        IShellItem_Release(item);
    }
    if (SUCCEEDED(hr) && (!*path || !ordinary_path(*path))) {
        CoTaskMemFree(*path);
        *path = NULL;
        return E_INVALIDARG;
    }
    return hr;
}
static BOOL registered_path(const WCHAR *path) {
    DWORD bytes = 0;
    if (RegGetValueW(HKEY_CURRENT_USER,EXPLORER_KEY,EXPLORER_ROOTS,RRF_RT_REG_MULTI_SZ,NULL,NULL,&bytes) || !bytes) return FALSE;
    WCHAR *roots = HeapAlloc(GetProcessHeap(),HEAP_ZERO_MEMORY,(size_t)bytes + 2*sizeof(WCHAR));
    if (!roots) return FALSE;
    BOOL matches = FALSE;
    if (!RegGetValueW(HKEY_CURRENT_USER,EXPLORER_KEY,EXPLORER_ROOTS,RRF_RT_REG_MULTI_SZ,NULL,roots,&bytes)) {
        size_t selected = wcslen(path);
        for (WCHAR *root = roots; *root; root += wcslen(root)+1) {
            size_t n = wcslen(root);
            if (selected >= n && CompareStringOrdinal(root,(int)n,path,(int)n,TRUE)==CSTR_EQUAL &&
                (selected==n || root[n-1]==L'\\' || path[n]==L'\\')) { matches=TRUE; break; }
        }
    }
    HeapFree(GetProcessHeap(),0,roots);
    return matches;
}
static HRESULT STDMETHODCALLTYPE command_query(IExplorerCommand *self, REFIID iid, void **output) {
    if (!output) return E_POINTER;
    *output = NULL;
    if (!IsEqualIID(iid, &IID_IUnknown) && !IsEqualIID(iid, &IID_IExplorerCommand)) return E_NOINTERFACE;
    *output = self;
    IExplorerCommand_AddRef(self);
    return S_OK;
}
static ULONG STDMETHODCALLTYPE command_add(IExplorerCommand *self) {
    return InterlockedIncrement(&((Command*)self)->references);
}
static ULONG STDMETHODCALLTYPE command_release(IExplorerCommand *self) {
    LONG remaining = InterlockedDecrement(&((Command*)self)->references);
    if (!remaining) {
        HeapFree(GetProcessHeap(), 0, self);
        InterlockedDecrement(&live_objects);
    }
    return remaining;
}
static HRESULT STDMETHODCALLTYPE command_title(IExplorerCommand *self, IShellItemArray *items, LPWSTR *output) {
    (void)items;
    return copy_text(entries[((Command*)self)->index].label, output);
}
static HRESULT STDMETHODCALLTYPE command_icon(IExplorerCommand *self, IShellItemArray *items, LPWSTR *output) {
    (void)items;
    if (!output) return E_POINTER;
    *output = NULL;
    if (((Command*)self)->index) return E_NOTIMPL;
    WCHAR path[LONG_PATH_CHARS + ARRAYSIZE(L",0") - 1];
    DWORD n = GetModuleFileNameW(module, path, ARRAYSIZE(path)-2);
    if (!n || n == ARRAYSIZE(path)-2) return HRESULT_FROM_WIN32(GetLastError());
    wcscpy(path+n,L",0");
    return copy_text(path,output);
}
static HRESULT STDMETHODCALLTYPE command_tip(IExplorerCommand *self, IShellItemArray *items, LPWSTR *output) {
    return command_title(self, items, output);
}
static HRESULT STDMETHODCALLTYPE command_name(IExplorerCommand *self, GUID *output) {
    if (!output) return E_POINTER;
    *output = command_class;
    output->Data4[7] ^= (unsigned char)((Command*)self)->index;
    return S_OK;
}
static HRESULT STDMETHODCALLTYPE command_state(IExplorerCommand *self, IShellItemArray *items, BOOL slow, EXPCMDSTATE *state) {
    (void)self;
    (void)slow;
    if (!state) return E_POINTER;
    *state = ECS_HIDDEN;
    LPWSTR path = NULL;
    if (SUCCEEDED(selected_path(items, &path))) {
        if (registered_path(path)) *state = ECS_ENABLED;
        CoTaskMemFree(path);
    }
    return S_OK;
}
static HRESULT STDMETHODCALLTYPE command_invoke(IExplorerCommand *self, IShellItemArray *items, IBindCtx *context) {
    (void)context;
    unsigned index = ((Command*)self)->index;
    if (!index || index >= ARRAYSIZE(entries)) return E_NOTIMPL;
    LPWSTR path = NULL;
    HRESULT hr = selected_path(items, &path);
    if (FAILED(hr)) return hr;
    if (!registered_path(path)) {
        CoTaskMemFree(path);
        return E_ACCESSDENIED;
    }
    // ordinary_path rejects embedded quotes. Only the trailing backslash run needs
    // doubling inside a quoted Windows argument (including a selected drive root).
    size_t pathLength = wcslen(path), trailing = 0;
    while (trailing < pathLength && path[pathLength - trailing - 1] == L'\\') ++trailing;
    size_t length = pathLength + trailing + wcslen(entries[index].id) + ARRAYSIZE(EXPLORER_ARGUMENT L"  \"\"");
    WCHAR *arguments = HeapAlloc(GetProcessHeap(), HEAP_ZERO_MEMORY, length * sizeof(WCHAR));
    if (!arguments) {
        CoTaskMemFree(path);
        return E_OUTOFMEMORY;
    }
    wcscpy(arguments, EXPLORER_ARGUMENT L" ");
    wcscat(arguments, entries[index].id);
    wcscat(arguments, L" \"");
    wcscat(arguments, path);
    size_t argumentLength = wcslen(arguments);
    for (size_t i = 0; i < trailing; ++i) arguments[argumentLength++] = L'\\';
    arguments[argumentLength++] = L'"';
    arguments[argumentLength] = 0;
    WCHAR app[PACKAGE_FAMILY_NAME_MAX_LENGTH + ARRAYSIZE(EXPLORER_APP)];
    UINT32 capacity = PACKAGE_FAMILY_NAME_MAX_LENGTH + 1;
    hr = HRESULT_FROM_WIN32(GetCurrentPackageFamilyName(&capacity,app));
    if (SUCCEEDED(hr)) {
        wcscat(app,EXPLORER_APP);
        IApplicationActivationManager *manager = NULL;
        hr = CoCreateInstance(&CLSID_ApplicationActivationManager,NULL,CLSCTX_LOCAL_SERVER,&IID_IApplicationActivationManager,(void**)&manager);
        if (SUCCEEDED(hr)) {
            DWORD pid;
            hr = IApplicationActivationManager_ActivateApplication(manager,app,arguments,AO_NONE,&pid);
            IApplicationActivationManager_Release(manager);
        }
    }
    if (FAILED(hr)) show_open_failure(entries[0].label, hr);
    HeapFree(GetProcessHeap(),0,arguments);
    CoTaskMemFree(path);
    return hr;
}
static HRESULT STDMETHODCALLTYPE command_flags(IExplorerCommand *self, EXPCMDFLAGS *flags) {
    if (!flags) return E_POINTER;
    *flags = ((Command*)self)->index ? ECF_DEFAULT : ECF_HASSUBCOMMANDS;
    return S_OK;
}
static HRESULT STDMETHODCALLTYPE command_children(IExplorerCommand *self, IEnumExplorerCommand **output) {
    if (!output) return E_POINTER;
    *output = NULL;
    return ((Command*)self)->index ? E_NOTIMPL : make_enumerator(1, output);
}
static const IExplorerCommandVtbl command_vtable = {command_query,command_add,command_release,command_title,command_icon,command_tip,command_name,command_state,command_invoke,command_flags,command_children};
static HRESULT make_command(unsigned index, IExplorerCommand **output) {
    if (!output) return E_POINTER;
    *output = NULL;
    Command *value = HeapAlloc(GetProcessHeap(), HEAP_ZERO_MEMORY, sizeof(*value));
    if (!value) return E_OUTOFMEMORY;
    value->iface.lpVtbl = &command_vtable;
    value->references = 1;
    value->index = index;
    InterlockedIncrement(&live_objects);
    *output = &value->iface;
    return S_OK;
}
static HRESULT STDMETHODCALLTYPE enum_query(IEnumExplorerCommand *self, REFIID iid, void **output) {
    if (!output) return E_POINTER;
    *output = NULL;
    if (!IsEqualIID(iid,&IID_IUnknown) && !IsEqualIID(iid,&IID_IEnumExplorerCommand)) return E_NOINTERFACE;
    *output = self;
    IEnumExplorerCommand_AddRef(self);
    return S_OK;
}
static ULONG STDMETHODCALLTYPE enum_add(IEnumExplorerCommand *self) {
    return InterlockedIncrement(&((Commands*)self)->references);
}
static ULONG STDMETHODCALLTYPE enum_release(IEnumExplorerCommand *self) {
    LONG remaining = InterlockedDecrement(&((Commands*)self)->references);
    if (!remaining) {
        HeapFree(GetProcessHeap(),0,self);
        InterlockedDecrement(&live_objects);
    }
    return remaining;
}
static HRESULT STDMETHODCALLTYPE enum_next(IEnumExplorerCommand *self, ULONG count, IExplorerCommand **output, ULONG *fetched) {
    if (!output || (!fetched && count != 1)) return E_POINTER;
    ULONG done = 0;
    Commands *value = (Commands*)self;
    if (fetched) *fetched = 0;
    for (; done < count && value->next < ARRAYSIZE(entries); ++done) {
        HRESULT hr = make_command(value->next, &output[done]);
        if (FAILED(hr)) {
            if (fetched) *fetched = done;
            return hr;
        }
        ++value->next;
    }
    if (fetched) *fetched = done;
    return done == count ? S_OK : S_FALSE;
}
static HRESULT STDMETHODCALLTYPE enum_skip(IEnumExplorerCommand *self, ULONG count) {
    Commands *value = (Commands*)self;
    unsigned available = (unsigned)ARRAYSIZE(entries)-value->next;
    if (count > available) {
        value->next = ARRAYSIZE(entries);
        return S_FALSE;
    }
    value->next += count;
    return S_OK;
}
static HRESULT STDMETHODCALLTYPE enum_reset(IEnumExplorerCommand *self) {
    ((Commands*)self)->next = 1;
    return S_OK;
}
static HRESULT STDMETHODCALLTYPE enum_clone(IEnumExplorerCommand *self, IEnumExplorerCommand **output) {
    return make_enumerator(((Commands*)self)->next, output);
}
static const IEnumExplorerCommandVtbl enum_vtable = {enum_query,enum_add,enum_release,enum_next,enum_skip,enum_reset,enum_clone};
static HRESULT make_enumerator(unsigned next, IEnumExplorerCommand **output) {
    if (!output) return E_POINTER;
    *output = NULL;
    Commands *value = HeapAlloc(GetProcessHeap(),HEAP_ZERO_MEMORY,sizeof(*value));
    if (!value) return E_OUTOFMEMORY;
    value->iface.lpVtbl = &enum_vtable;
    value->references = 1;
    value->next = next;
    InterlockedIncrement(&live_objects);
    *output = &value->iface;
    return S_OK;
}
static HRESULT STDMETHODCALLTYPE factory_query(IClassFactory *self, REFIID iid, void **output) {
    if (!output) return E_POINTER;
    *output = NULL;
    if (!IsEqualIID(iid,&IID_IUnknown) && !IsEqualIID(iid,&IID_IClassFactory)) return E_NOINTERFACE;
    *output = self;
    IClassFactory_AddRef(self);
    return S_OK;
}
static ULONG STDMETHODCALLTYPE factory_add(IClassFactory *self) {
    return InterlockedIncrement(&((Factory*)self)->references);
}
static ULONG STDMETHODCALLTYPE factory_release(IClassFactory *self) {
    LONG remaining = InterlockedDecrement(&((Factory*)self)->references);
    if (!remaining) {
        HeapFree(GetProcessHeap(),0,self);
        InterlockedDecrement(&live_objects);
    }
    return remaining;
}
static HRESULT STDMETHODCALLTYPE factory_create(IClassFactory *self, IUnknown *outer, REFIID iid, void **output) {
    (void)self;
    if (!output) return E_POINTER;
    *output = NULL;
    if (outer) return CLASS_E_NOAGGREGATION;
    IExplorerCommand *command = NULL;
    HRESULT hr = make_command(0,&command);
    if (SUCCEEDED(hr)) {
        hr = IExplorerCommand_QueryInterface(command,iid,output);
        IExplorerCommand_Release(command);
    }
    return hr;
}
static HRESULT STDMETHODCALLTYPE factory_lock(IClassFactory *self, BOOL lock) {
    (void)self;
    if (lock) InterlockedIncrement(&server_locks);
    else InterlockedDecrement(&server_locks);
    return S_OK;
}
static const IClassFactoryVtbl factory_vtable = {factory_query,factory_add,factory_release,factory_create,factory_lock};
HRESULT WINAPI DllGetClassObject(REFCLSID clsid, REFIID iid, void **output) {
    if (!output) return E_POINTER;
    *output = NULL;
    if (!IsEqualCLSID(clsid,&command_class)) return CLASS_E_CLASSNOTAVAILABLE;
    Factory *value = HeapAlloc(GetProcessHeap(),HEAP_ZERO_MEMORY,sizeof(*value));
    if (!value) return E_OUTOFMEMORY;
    value->iface.lpVtbl = &factory_vtable;
    value->references = 1;
    InterlockedIncrement(&live_objects);
    HRESULT hr = IClassFactory_QueryInterface(&value->iface,iid,output);
    IClassFactory_Release(&value->iface);
    return hr;
}
HRESULT WINAPI DllCanUnloadNow(void) {
    return !live_objects && !server_locks ? S_OK : S_FALSE;
}
BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID reserved) {
    (void)reserved;
    if (reason == DLL_PROCESS_ATTACH) {
        module = instance;
        DisableThreadLibraryCalls(instance);
    }
    return TRUE;
}
