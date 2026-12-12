#pragma once
#include <wchar.h>

static void show_open_failure(PCWSTR title, HRESULT hr) {
    WCHAR message[ARRAYSIZE(EXPLORER_OPEN_FAILED L" (0xFFFFFFFF)")];
    swprintf(message, ARRAYSIZE(message), L"%ls (0x%08lX)", EXPLORER_OPEN_FAILED, (unsigned long)hr);
    MessageBoxW(NULL, message, title, MB_OK | MB_ICONERROR);
}
