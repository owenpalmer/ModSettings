// SoDRestart.exe: says "Restarting the game" in a small window while School of Dragons restarts.
//
// The game allows one copy of itself at a time, so a new one can't load behind the old one, and starting takes a while.
// ModSettings starts this when its Restart button appears (Restarter.cs). It waits, without a window, for the click. Then
// it opens its window in the middle of the game's screen, waits for the game to quit, starts it again with the same
// command line, and leaves once the new game's window is there. If the game closes without a click, so does this.
//
// Everything comes in through the environment (and is left out of what the new game gets):
//   SODRESTART_PID      the running game
//   SODRESTART_EXE      its program, SODRESTART_CMDLINE its command line, SODRESTART_DIR its working folder
//   SODRESTART_IMAGE    a .bmp of the message, as the game drew it
//   SODRESTART_DOTS     "x y radius", in the image's pixels from its top left: where the three moving dots go
//   SODRESTART_GO       event the game sets on the click
//   SODRESTART_UP       event we set once our window is on screen; the game hides its own and quits after that
//   SODRESTART_LOG      log file
#define UNICODE
#define _UNICODE
#include <windows.h>
#include <math.h>
#include <stdarg.h>
#include <stdio.h>
#include <stdlib.h>
#include <wchar.h>

#define QUIT_LIMIT    10000   // ms for the old game to quit by itself; then it is ended (it only gets this far by hanging)
#define START_LIMIT  120000   // ms for the new game's window to appear
#define OVERLAP         300   // ms we stay once it has
#define FRAME            33

static HWND notice;
static HDC canvas;                    // what the window shows: the picture, scaled, with the dots on it
static DWORD *pixels, *clean;         // its pixels, and the same without dots
static int width, height;             // of the window's inside
static double dotX, dotY, dotR;       // in the window's pixels
static BOOL dismissed;
static ULONGLONG t0;
static FILE *logFile;

static void say(const char *format, ...)
{
    if (!logFile)
        return;
    va_list args;
    va_start(args, format);
    fprintf(logFile, "%6.2f s  ", (GetTickCount64() - t0) / 1000.0);
    vfprintf(logFile, format, args);
    fputc('\n', logFile);
    fflush(logFile);
    va_end(args);
}

static WCHAR *env(const WCHAR *name)
{
    DWORD n = GetEnvironmentVariableW(name, NULL, 0);
    if (n == 0)
        return NULL;
    WCHAR *value = malloc(n * sizeof(WCHAR));
    GetEnvironmentVariableW(name, value, n);
    return value;
}

// ---------------------------------------------------------------------------------------------- the picture

/// Loads the message and picks the size of the window's inside: a fixed part of the screen, in the message's shape.
static BOOL load_picture(const WCHAR *file, int screenHeight)
{
    HBITMAP image = LoadImageW(NULL, file, IMAGE_BITMAP, 0, 0, LR_LOADFROMFILE | LR_CREATEDIBSECTION);
    BITMAP info;
    if (!image || !GetObjectW(image, sizeof info, &info) || info.bmWidth <= 0 || info.bmHeight <= 0)
        return FALSE;
    width = max(320, screenHeight * 45 / 100);
    double scale = (double)width / info.bmWidth;
    height = (int)(info.bmHeight * scale + 0.5);

    BITMAPINFO dib = { .bmiHeader = { .biSize = sizeof(BITMAPINFOHEADER), .biWidth = width, .biHeight = -height,
                                      .biPlanes = 1, .biBitCount = 32, .biCompression = BI_RGB } };
    canvas = CreateCompatibleDC(NULL);
    HBITMAP target = CreateDIBSection(canvas, &dib, DIB_RGB_COLORS, (void **)&pixels, NULL, 0);
    if (!target)
        return FALSE;
    SelectObject(canvas, target);
    HDC source = CreateCompatibleDC(NULL);
    HGDIOBJ old = SelectObject(source, image);
    SetStretchBltMode(canvas, HALFTONE);
    SetBrushOrgEx(canvas, 0, 0, NULL);
    StretchBlt(canvas, 0, 0, width, height, source, 0, 0, info.bmWidth, info.bmHeight, SRCCOPY);
    SelectObject(source, old);
    DeleteDC(source);
    DeleteObject(image);
    GdiFlush();

    WCHAR *dots = env(L"SODRESTART_DOTS");
    if (dots)
    {
        WCHAR *end = dots;
        dotX = wcstod(end, &end) * scale;
        dotY = wcstod(end, &end) * scale;
        dotR = wcstod(end, &end) * scale;
    }
    clean = malloc((size_t)width * height * 4);
    if (!clean)
        return FALSE;
    memcpy(clean, pixels, (size_t)width * height * 4);
    return TRUE;
}

/// Three dots lighting up one after the other, under the text.
static void draw_dots(HDC dc)
{
    if (dotR <= 0)
        return;
    const int color[3] = { 0x8c, 0xd8, 0xff }; // blue, green, red: the gold of the game's headings
    double phase = (GetTickCount64() - t0) / 1000.0 * 1.1;
    int left = max(0, (int)(dotX - 6 * dotR)), right = min(width, (int)(dotX + 6 * dotR) + 1);
    int top = max(0, (int)(dotY - 2 * dotR)), bottom = min(height, (int)(dotY + 2 * dotR) + 1);
    for (int y = top; y < bottom; y++)
        for (int x = left; x < right; x++)
        {
            double light = 0;
            for (int i = 0; i < 3; i++)
            {
                double dx = x + 0.5 - (dotX + (i - 1) * 4 * dotR), dy = y + 0.5 - dotY;
                double edge = dotR + 0.5 - sqrt(dx * dx + dy * dy);
                double turn = phase - i * 0.18;
                turn -= floor(turn);
                double glow = turn < 0.5 ? 1 - (turn < 0.25 ? 0.25 - turn : turn - 0.25) * 4 : 0;
                light = max(light, max(0, min(1, edge)) * (0.3 + 0.7 * glow));
            }
            BYTE *from = (BYTE *)&clean[y * width + x], *to = (BYTE *)&pixels[y * width + x];
            for (int c = 0; c < 3; c++)
                to[c] = (BYTE)(from[c] + (color[c] - from[c]) * light);
        }
    BitBlt(dc, left, top, right - left, bottom - top, canvas, left, top, SRCCOPY);
}

static LRESULT CALLBACK on_message(HWND window, UINT message, WPARAM w, LPARAM l)
{
    switch (message)
    {
        case WM_ERASEBKGND:
            return 1;
        case WM_PAINT:
        {
            PAINTSTRUCT paint;
            HDC dc = BeginPaint(window, &paint);
            BitBlt(dc, 0, 0, width, height, canvas, 0, 0, SRCCOPY);
            EndPaint(window, &paint);
            return 0;
        }
        case WM_CLOSE: // Alt+F4: the player doesn't want to look at it; the restart carries on
            dismissed = TRUE;
            ShowWindow(window, SW_HIDE);
            return 0;
    }
    return DefWindowProcW(window, message, w, l);
}

// ---------------------------------------------------------------------------------------------- windows

struct search { DWORD process; HWND found; };

static BOOL CALLBACK look(HWND window, LPARAM l)
{
    struct search *s = (struct search *)l;
    DWORD process;
    WCHAR name[32];
    GetWindowThreadProcessId(window, &process);
    if (process == s->process && IsWindowVisible(window) && GetClassNameW(window, name, 32) && !wcscmp(name, L"UnityWndClass"))
    {
        s->found = window;
        return FALSE;
    }
    return TRUE;
}

static HWND game_window(DWORD process)
{
    struct search s = { process, NULL };
    EnumWindows(look, (LPARAM)&s);
    return s.found;
}

/// Stays above the game's window, but not above whatever else the player switched to.
static BOOL keep_in_front(DWORD game)
{
    static BOOL raised;
    HWND front = GetForegroundWindow();
    DWORD process = 0;
    if (front)
        GetWindowThreadProcessId(front, &process);
    BOOL ours = !front || front == notice || process == game;
    if (ours || raised != ours)
        SetWindowPos(notice, ours ? HWND_TOPMOST : HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    raised = ours;
    return ours;
}

static BOOL open_notice(HWND game, HICON icon)
{
    MONITORINFO monitor = { .cbSize = sizeof monitor };
    GetMonitorInfoW(MonitorFromWindow(game, MONITOR_DEFAULTTONEAREST), &monitor);
    RECT screen = monitor.rcMonitor;
    WCHAR *image = env(L"SODRESTART_IMAGE");
    if (!image || !load_picture(image, screen.bottom - screen.top))
        return FALSE;

    WNDCLASSEXW class = { .cbSize = sizeof class, .lpfnWndProc = on_message, .hInstance = GetModuleHandleW(NULL),
                          .hIcon = icon, .hCursor = LoadCursorW(NULL, (LPCWSTR)IDC_APPSTARTING),
                          .lpszClassName = L"SoDRestart" };
    RegisterClassExW(&class);
    const DWORD style = WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX;
    int middleX = (screen.left + screen.right) / 2, middleY = (screen.top + screen.bottom) / 2;
    notice = CreateWindowExW(0, L"SoDRestart", L"School of Dragons", style, middleX - width / 2, middleY - height / 2, width, height,
                             NULL, NULL, class.hInstance, NULL);
    if (!notice)
        return FALSE;

    // The title bar's size depends on the screen's scaling (Windows 10 and later say for which; before, there was one).
    HMODULE user32 = GetModuleHandleW(L"user32.dll");
    UINT (WINAPI *dpi)(HWND) = (void *)GetProcAddress(user32, "GetDpiForWindow");
    BOOL (WINAPI *adjust)(RECT *, DWORD, BOOL, DWORD, UINT) = (void *)GetProcAddress(user32, "AdjustWindowRectExForDpi");
    RECT outside = { 0, 0, width, height };
    if (!dpi || !adjust || !adjust(&outside, style, FALSE, 0, dpi(notice)))
        AdjustWindowRectEx(&outside, style, FALSE, 0);
    int w = outside.right - outside.left, h = outside.bottom - outside.top;
    SetWindowPos(notice, NULL, middleX - w / 2, middleY - h / 2, w, h, SWP_NOZORDER | SWP_NOACTIVATE);
    ShowWindow(notice, SW_SHOW);
    SetForegroundWindow(notice);
    UpdateWindow(notice);
    return TRUE;
}

// ---------------------------------------------------------------------------------------------- the game

/// Our environment for the new game, without what the old one's start left in it. Doorstop (BepInEx's loader) marks the
/// environment so that programs the game starts aren't modded too; with those marks the game would come back without mods.
static WCHAR *game_environment(void)
{
    WCHAR *all = GetEnvironmentStringsW(), *at;
    size_t size = 0;
    for (at = all; *at; at += wcslen(at) + 1)
        size += wcslen(at) + 1;
    WCHAR *result = malloc((size + 2) * sizeof(WCHAR)), *to = result;
    for (at = all; *at; at += wcslen(at) + 1)
    {
        if (!_wcsnicmp(at, L"DOORSTOP_", 9) || !_wcsnicmp(at, L"SODRESTART_", 11))
            continue;
        wcscpy(to, at);
        to += wcslen(to) + 1;
    }
    to[0] = to[1] = 0;
    FreeEnvironmentStringsW(all);
    return result;
}

/// Handles messages and moves the dots until `handle` is signaled or `limit` passes; TRUE if it was signaled.
static BOOL idle(HANDLE handle, DWORD limit)
{
    ULONGLONG end = GetTickCount64() + limit;
    for (;;)
    {
        ULONGLONG now = GetTickCount64();
        DWORD wait = MsgWaitForMultipleObjects(1, &handle, FALSE, now >= end ? 0 : (DWORD)(end - now), QS_ALLINPUT);
        if (wait == WAIT_OBJECT_0)
            return TRUE;
        if (wait != WAIT_OBJECT_0 + 1)
            return FALSE;
        MSG message;
        while (PeekMessageW(&message, NULL, 0, 0, PM_REMOVE))
        {
            TranslateMessage(&message);
            DispatchMessageW(&message);
        }
    }
}

static void frame(void)
{
    if (dismissed)
        return;
    HDC dc = GetDC(notice);
    draw_dots(dc);
    ReleaseDC(notice, dc);
}

static int fail(const char *what)
{
    say("%s (error %lu)", what, GetLastError());
    return 1;
}

int WINAPI WinMain(HINSTANCE instance, HINSTANCE previous, LPSTR line, int show)
{
    (void)previous, (void)line, (void)show;
    t0 = GetTickCount64();
    WCHAR *log = env(L"SODRESTART_LOG"), *pid = env(L"SODRESTART_PID"), *exe = env(L"SODRESTART_EXE");
    WCHAR *commandLine = env(L"SODRESTART_CMDLINE"), *folder = env(L"SODRESTART_DIR");
    WCHAR *goName = env(L"SODRESTART_GO"), *upName = env(L"SODRESTART_UP");
    if (log)
        logFile = _wfopen(log, L"w");
    if (!pid || !exe || !commandLine || !goName || !upName)
        return fail("Not started by the game's Restart button: nothing to do");

    // Real pixels, like the game: without this a scaled-up desktop would stretch our window.
    BOOL (WINAPI *awareness)(HANDLE) = (void *)GetProcAddress(GetModuleHandleW(L"user32.dll"), "SetProcessDpiAwarenessContext");
    if (!awareness || !awareness((HANDLE)-4))
        SetProcessDPIAware();

    DWORD oldId = wcstoul(pid, NULL, 10);
    HANDLE oldGame = OpenProcess(SYNCHRONIZE | PROCESS_TERMINATE, FALSE, oldId);
    HANDLE go = OpenEventW(SYNCHRONIZE, FALSE, goName), up = OpenEventW(EVENT_MODIFY_STATE, FALSE, upName);
    if (!oldGame || !go || !up)
        return fail("Can't find the running game");
    HICON icon = ExtractIconW(instance, exe, 0);
    say("ready");
    HANDLE first[2] = { go, oldGame };
    if (WaitForMultipleObjects(2, first, FALSE, INFINITE) != WAIT_OBJECT_0)
    {
        say("the game closed without a restart");
        return 0;
    }
    t0 = GetTickCount64();
    say("Restart was clicked");

    HWND window = game_window(oldId);
    if (!window)
        return fail("Can't find the game's window");
    RECT place;
    GetWindowRect(window, &place);
    BOOL framed = (GetWindowLongW(window, GWL_STYLE) & WS_CAPTION) == WS_CAPTION;
    if (!open_notice(window, icon))
        return fail("Can't open the window");
    keep_in_front(oldId);
    frame();
    GdiFlush();
    say("our window is up: %dx%d inside", width, height);
    SetEvent(up);

    for (ULONGLONG since = GetTickCount64(); !idle(oldGame, FRAME); frame(), keep_in_front(oldId))
        if (GetTickCount64() - since > QUIT_LIMIT)
        {
            say("the game hasn't quit: ending it");
            TerminateProcess(oldGame, 1);
            since = GetTickCount64();
        }
    say("the game has quit");

    STARTUPINFOW startup = { .cb = sizeof startup };
    PROCESS_INFORMATION game;
    if (!CreateProcessW(exe, commandLine, NULL, NULL, FALSE, CREATE_UNICODE_ENVIRONMENT, game_environment(), folder, &startup, &game))
    {
        fail("Can't start the game again");
        MessageBoxW(notice, L"School of Dragons has closed, but couldn't be started again.\nStart it the way you normally do.",
                    L"Restart", MB_ICONWARNING | MB_SETFOREGROUND);
        return 1;
    }
    AllowSetForegroundWindow(game.dwProcessId);
    say("started it again");

    HWND newWindow;
    BOOL front = TRUE;
    for (ULONGLONG since = GetTickCount64(); !(newWindow = game_window(game.dwProcessId));)
    {
        if (idle(game.hProcess, FRAME))
        {
            say("the new game closed before its window was up");
            ShowWindow(notice, SW_HIDE);
            MessageBoxW(NULL, L"School of Dragons closed again while starting.\nStart it the way you normally do.",
                        L"Restart", MB_ICONWARNING | MB_SETFOREGROUND);
            return 1;
        }
        if (GetTickCount64() - since > START_LIMIT)
        {
            say("no window from the new game: leaving anyway");
            DestroyWindow(notice);
            return 1;
        }
        frame();
        front = keep_in_front(game.dwProcessId);
    }
    say("its window is up");
    if (framed) // where the player had it. Asynchronous: the game is busy loading
        SetWindowPos(newWindow, NULL, place.left, place.top, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
    // Stay until it has the focus. If we go right as it appears, the desktop can move the focus from us to nothing and only
    // then to the game; when the game notices that, Unity's startup logo stops at its first, nearly invisible frame until
    // the game has loaded. This makes it rarer, not impossible (PROTOTYPE.md).
    for (ULONGLONG since = GetTickCount64(); GetTickCount64() - since < OVERLAP && !idle(game.hProcess, FRAME);)
        frame();
    if (front && !dismissed && GetForegroundWindow() == notice)
        SetForegroundWindow(newWindow);
    DestroyWindow(notice);
    say("done");
    return 0;
}
