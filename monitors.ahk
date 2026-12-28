#Requires AutoHotkey v2.0
#SingleInstance Force
Persistent

; app => [left, top, width, height] as fractions of the screen
rules := Map()
rules.CaseSense := false
rules["Spotify.exe"] := [0, 0.67, 1, 0.33]   ; bottom third
rules["chrome.exe"]  := [0, 0,    1, 0.67]   ; top two thirds
; rules["*"]         := [0, 0,    1, 0.5]    ; all other apps: top half

startMon := 0
Hook(0x000A, MoveStart)  ; drag begins
Hook(0x000B, MoveEnd)    ; drag ends

Hook(event, fn) {
    DllCall("SetWinEventHook", "UInt", event, "UInt", event, "Ptr", 0,
        "Ptr", CallbackCreate(fn, "F", 7), "UInt", 0, "UInt", 0, "UInt", 0)
}

GetMon(hwnd) => DllCall("MonitorFromWindow", "Ptr", hwnd, "UInt", 2, "Ptr")

MoveStart(hook, event, hwnd, *) {
    global startMon := GetMon(hwnd)
}

MoveEnd(hook, event, hwnd, *) {
    ; hold Ctrl while dropping to keep the window's size
    if (GetMon(hwnd) != startMon && !GetKeyState("Ctrl", "P"))
        SetTimer(() => Place(hwnd), -50)
}

Place(hwnd) {
    try {
        DllCall("SetThreadDpiAwarenessContext", "Ptr", -4)
        app := WinGetProcessName(hwnd)
        key := rules.Has(app) ? app : "*"
        if !rules.Has(key) || !(WinGetStyle(hwnd) & 0x40000)  ; resizable only
            return
        info := Buffer(40, 0)
        NumPut("UInt", 40, info)
        DllCall("GetMonitorInfo", "Ptr", GetMon(hwnd), "Ptr", info)
        if (NumGet(info, 36, "UInt") & 1)  ; skip the main monitor
            return
        L := NumGet(info, 20, "Int"), T := NumGet(info, 24, "Int")
        W := NumGet(info, 28, "Int") - L, H := NumGet(info, 32, "Int") - T
        r := rules[key]
        WinRestore(hwnd)
        WinMove(L + r[1]*W, T + r[2]*H, r[3]*W, r[4]*H, hwnd)
    }
}

!+4::Run "ms-screenclip:"   ; Alt+Shift+4 opens the snipping box