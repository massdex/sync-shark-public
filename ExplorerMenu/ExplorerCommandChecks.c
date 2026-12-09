#define COBJMACROS
#define CINTERFACE
#ifndef UNICODE
#define UNICODE
#endif
#include <windows.h>
#include <shobjidl.h>
#include <shlobj.h>
#include <stdio.h>
#include <wchar.h>
#include "ExplorerCommands.g.h"
static int checks;
#define CHECK(test) do { if (!(test)) { wprintf(L"FAILED line %d\n", __LINE__); return 1; } ++checks; } while(0)
typedef HRESULT (WINAPI *ClassObject)(REFCLSID, REFIID, void**);
typedef HRESULT (WINAPI *CanUnload)(void);
static int visible(IExplorerCommand *command, PCWSTR path, int count, EXPCMDSTATE expected) {
    PIDLIST_ABSOLUTE id = NULL;
    HRESULT hr = path ? SHParseDisplayName(path,NULL,&id,0,NULL) : SHGetKnownFolderIDList(&FOLDERID_ComputerFolder,0,NULL,&id);
    CHECK(SUCCEEDED(hr)); PCIDLIST_ABSOLUTE ids[] = {id,id}; IShellItemArray *selection = NULL;
    CHECK(SUCCEEDED(SHCreateShellItemArrayFromIDLists(count,ids,&selection)));
    EXPCMDSTATE state; CHECK(SUCCEEDED(IExplorerCommand_GetState(command,selection,FALSE,&state)) && state==expected);
    IShellItemArray_Release(selection); CoTaskMemFree(id); return 0;
}
int wmain(int argc, wchar_t **argv) {
    CHECK(argc == 6); CHECK(SUCCEEDED(CoInitializeEx(NULL, COINIT_APARTMENTTHREADED)));
    GUID clsid = {0xb2251d9a,0x7803,0x4f1f,{0x8f,0xe8,0xcb,0xda,0x28,0x4b,0xd5,0xe9}};
    HMODULE module = LoadLibraryExW(argv[1], NULL, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32); CHECK(module != NULL);
    ClassObject get = (ClassObject)(void*)GetProcAddress(module,"DllGetClassObject");
    CanUnload unload = (CanUnload)(void*)GetProcAddress(module,"DllCanUnloadNow"); CHECK(get && unload); CHECK(unload() == S_OK);
    IClassFactory *factory = NULL; CHECK(SUCCEEDED(get(&clsid,&IID_IClassFactory,(void**)&factory))); CHECK(unload() == S_FALSE);
    IExplorerCommand *command = NULL; CHECK(SUCCEEDED(IClassFactory_CreateInstance(factory,NULL,&IID_IExplorerCommand,(void**)&command)));
    LPWSTR title = NULL; CHECK(SUCCEEDED(IExplorerCommand_GetTitle(command,NULL,&title)) && !wcscmp(title,entries[0].label)); CoTaskMemFree(title);
    LPWSTR icon = NULL; CHECK(IExplorerCommand_GetIcon(command,NULL,&icon)==S_OK && icon);
    WCHAR *index = wcsrchr(icon,L','); CHECK(index && !wcscmp(index,L",0")); *index=0;
    CHECK(!_wcsicmp(icon,argv[1]));
    HICON extracted = NULL; CHECK(ExtractIconExW(icon,0,&extracted,NULL,1)==1 && extracted); DestroyIcon(extracted); CoTaskMemFree(icon);
    EXPCMDFLAGS flags; CHECK(SUCCEEDED(IExplorerCommand_GetFlags(command,&flags)) && flags == ECF_HASSUBCOMMANDS);
    EXPCMDSTATE state; CHECK(SUCCEEDED(IExplorerCommand_GetState(command,NULL,FALSE,&state)) && state == ECS_HIDDEN);
    /* Redirect this process's HKCU before loading a projection; never inspect product roots. */
    WCHAR fixture[100]; swprintf(fixture,ARRAYSIZE(fixture),L"Software\\ExplorerMenuFixture-%lu",GetCurrentProcessId());
    HKEY isolated, projection; DWORD disposition;
    CHECK(RegCreateKeyExW(HKEY_CURRENT_USER,fixture,0,NULL,REG_OPTION_VOLATILE,KEY_ALL_ACCESS,NULL,&isolated,&disposition)==ERROR_SUCCESS && disposition==REG_CREATED_NEW_KEY);
    CHECK(RegOverridePredefKey(HKEY_CURRENT_USER,isolated)==ERROR_SUCCESS);
    CHECK(!visible(command,argv[2],1,ECS_HIDDEN));
    CHECK(RegCreateKeyExW(isolated,EXPLORER_KEY,0,NULL,REG_OPTION_VOLATILE,KEY_ALL_ACCESS,NULL,&projection,NULL)==ERROR_SUCCESS);
    WCHAR root[32768]={0}; CHECK(wcslen(argv[2])+2<ARRAYSIZE(root)); wcscpy(root,argv[2]);
    CHECK(RegSetValueExW(projection,L"LocalRoots",0,REG_MULTI_SZ,(BYTE*)root,(DWORD)((wcslen(root)+2)*sizeof(WCHAR)))==ERROR_SUCCESS);
    CHECK(!visible(command,argv[2],1,ECS_ENABLED) && !visible(command,argv[3],1,ECS_ENABLED) && !visible(command,argv[4],1,ECS_ENABLED));
    CHECK(!visible(command,argv[5],1,ECS_HIDDEN) && !visible(command,argv[4],2,ECS_HIDDEN) && !visible(command,NULL,1,ECS_HIDDEN));
    CHECK(RegDeleteValueW(projection,L"LocalRoots")==ERROR_SUCCESS && !visible(command,argv[4],1,ECS_HIDDEN));
    RegCloseKey(projection); CHECK(RegOverridePredefKey(HKEY_CURRENT_USER,NULL)==ERROR_SUCCESS); RegCloseKey(isolated);
    CHECK(RegDeleteTreeW(HKEY_CURRENT_USER,fixture)==ERROR_SUCCESS);
    IEnumExplorerCommand *items = NULL; CHECK(SUCCEEDED(IExplorerCommand_EnumSubCommands(command,&items)));
    GUID prior = clsid;
    for (size_t i = 1; i < ARRAYSIZE(entries); ++i) {
        IExplorerCommand *child = NULL; ULONG count = 0; CHECK(IEnumExplorerCommand_Next(items,1,&child,&count) == S_OK && count == 1);
        CHECK(SUCCEEDED(IExplorerCommand_GetTitle(child,NULL,&title)) && !wcscmp(title,entries[i].label)); CoTaskMemFree(title);
        CHECK(IExplorerCommand_GetIcon(child,NULL,&icon)==E_NOTIMPL && !icon);
        GUID name; CHECK(SUCCEEDED(IExplorerCommand_GetCanonicalName(child,&name)) && !IsEqualGUID(&name,&prior)); prior = name;
        CHECK(IExplorerCommand_Invoke(child,NULL,NULL) == E_INVALIDARG); IExplorerCommand_Release(child);
    }
    IExplorerCommand *child = NULL; ULONG count = 10; CHECK(IEnumExplorerCommand_Next(items,1,&child,&count) == S_FALSE && count == 0);
    CHECK(SUCCEEDED(IEnumExplorerCommand_Reset(items))); IEnumExplorerCommand *copy = NULL; CHECK(SUCCEEDED(IEnumExplorerCommand_Clone(items,&copy)));
    CHECK(IEnumExplorerCommand_Skip(copy,100) == S_FALSE); IEnumExplorerCommand_Release(copy); IEnumExplorerCommand_Release(items);
    IExplorerCommand_Release(command); IClassFactory_Release(factory); CHECK(unload() == S_OK);
    factory = NULL; CHECK(get(&IID_IUnknown,&IID_IClassFactory,(void**)&factory) == CLASS_E_CLASSNOTAVAILABLE && factory == NULL);
    FreeLibrary(module); CoUninitialize(); wprintf(L"PASS %d real native Explorer COM checks; no registration or actions executed.\n",checks); return 0;
}
