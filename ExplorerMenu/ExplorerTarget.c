#include <windows.h>
#include <shlobj.h>
#include <pathcch.h>
#include "ExplorerTarget.g.h"
#include "ExplorerFailure.h"

/* Activate the installed Desktop, not a second copy without its sibling host. */
int WINAPI wWinMain(HINSTANCE instance, HINSTANCE previous, PWSTR arguments, int show) {
    (void)instance; (void)previous;
    PWSTR local = NULL, desktop = NULL;
    HRESULT hr = CoInitializeEx(NULL, COINIT_APARTMENTTHREADED);
    if (FAILED(hr)) return (int)hr;
    hr = SHGetKnownFolderPath(&FOLDERID_LocalAppData, KF_FLAG_NO_PACKAGE_REDIRECTION, NULL, &local);
    if (SUCCEEDED(hr)) hr = PathAllocCombine(local, EXPLORER_DESKTOP, PATHCCH_ALLOW_LONG_PATHS, &desktop);
    if (SUCCEEDED(hr)) {
        SHELLEXECUTEINFOW launch = {0};
        launch.cbSize = sizeof(launch); launch.fMask = SEE_MASK_NOASYNC | SEE_MASK_FLAG_NO_UI;
        launch.lpFile = desktop; launch.lpParameters = arguments; launch.nShow = show;
        if (!ShellExecuteExW(&launch)) {
            hr = HRESULT_FROM_WIN32(GetLastError());
            show_open_failure(EXPLORER_TITLE, hr);
        }
    }
    LocalFree(desktop); CoTaskMemFree(local); CoUninitialize();
    return (int)hr;
}
