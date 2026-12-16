/* Build with the same generated header and libraries as ExplorerTarget.c. No shell launch or real dialog. */
#include <windows.h>
#include <shlobj.h>
#include <wchar.h>
static int notices;
static int record_message(HWND parent, PCWSTR text, PCWSTR title, UINT flags) {
    (void)parent; (void)title; (void)flags;
    if (wcsstr(text, L"0x80010106")) ++notices; /* RPC_E_CHANGED_MODE */
    return IDOK;
}
#define MessageBoxW record_message
#include "ExplorerTarget.c"

int wmain(void) {
    if (FAILED(CoInitializeEx(NULL, COINIT_MULTITHREADED))) return 1;
    int result = wWinMain(NULL, NULL, L"", SW_HIDE);
    CoUninitialize();
    return result == (int)RPC_E_CHANGED_MODE && notices == 1 ? 0 : 1;
}
