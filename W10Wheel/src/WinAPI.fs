module WinAPI

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

#nowarn "9"

open System
open System.Reflection
open System.Runtime.InteropServices

// https://msdn.microsoft.com/library/windows/desktop/dd162805.aspx 
// http://www.pinvoke.net/default.aspx/Structures/POINT.html
[<Struct; StructLayout(LayoutKind.Sequential)>]
type POINT =
    val x: int32
    val y: int32

    new (_x, _y) = { x = _x; y = _y}

// A rectangle of the screen (GetWindowRect): right and bottom out of it
[<Struct; StructLayout(LayoutKind.Sequential)>]
type RECT =
    val mutable left: int32
    val mutable top: int32
    val mutable right: int32
    val mutable bottom: int32

// https://msdn.microsoft.com/library/windows/desktop/ms644970.aspx
// http://www.pinvoke.net/default.aspx/Structures/MSLLHOOKSTRUCT.html
[<StructLayout(LayoutKind.Sequential)>]
type MSLLHOOKSTRUCT =
    val pt          : POINT
    val mouseData   : uint32
    val flags       : uint32
    val time        : uint32
    val dwExtraInfo : unativeint

// https://msdn.microsoft.com/library/windows/desktop/ms644967.aspx
// http://pinvoke.net/default.aspx/Structures/KBDLLHOOKSTRUCT.html
[<StructLayout(LayoutKind.Sequential)>]
type KBDLLHOOKSTRUCT =
    val vkCode      : uint32
    val scanCode    : uint32
    val flags       : uint32
    val time        : uint32
    val dwExtraInfo : unativeint

// http://stackoverflow.com/questions/4177850/how-to-simulate-mouse-clicks-and-keypresses-in-f
// https://msdn.microsoft.com/library/windows/desktop/ms646273.aspx
// http://pinvoke.net/default.aspx/Structures/MOUSEINPUT.html
[<Struct; StructLayout(LayoutKind.Sequential)>]
type MOUSEINPUT =
    val dx          : int32
    val dy          : int32
    val mouseData   : uint32
    val dwFlags     : uint32
    val time        : uint32
    val dwExtraInfo : unativeint

    new(x, y, data, flags, _time, info) = {dx = x; dy = y; mouseData = data; dwFlags = flags; time = _time; dwExtraInfo = info}

// https://msdn.microsoft.com/library/ms646271.aspx
// http://pinvoke.net/default.aspx/Structures/KEYBDINPUT.html
[<Struct; StructLayout(LayoutKind.Sequential)>]
type KEYBDINPUT =
    val wVk         : int16
    val wScan       : int16
    val dwFlags     : uint32
    val time        : uint32
    val dwExtraInfo : unativeint

[<Struct; StructLayout(LayoutKind.Sequential)>]
type HARDWAREINPUT =
    val uMsg    : int32
    val wParamL : int16
    val wParamH : int16

[<Struct; StructLayout(LayoutKind.Sequential)>]
type MINPUT =
    val ``type`` : uint32
    val mi        : MOUSEINPUT

    new (_mi) = {``type`` = 0u; mi = _mi}

module Message =
    [<Literal>]
    let WM_KEYDOWN = 0x0100
    [<Literal>]
    let WM_KEYUP = 0x0101
    [<Literal>]
    let WM_SYSKEYDOWN = 0x0104
    [<Literal>]
    let WM_SYSKEYUP = 0x0105
    [<Literal>]
    let WM_MOUSEMOVE = 0x0200
    [<Literal>]
    let WM_LBUTTONDOWN = 0x0201
    [<Literal>]
    let WM_LBUTTONUP = 0x0202
    [<Literal>]
    let WM_LBUTTONDBLCLK = 0x0203
    [<Literal>]
    let WM_RBUTTONDOWN = 0x0204
    [<Literal>]
    let WM_RBUTTONUP = 0x0205
    [<Literal>]
    let WM_RBUTTONDBLCLK = 0x0206
    [<Literal>]
    let WM_MBUTTONDOWN = 0x207
    [<Literal>]
    let WM_MBUTTONUP = 0x208
    [<Literal>]
    let WM_MBUTTONDBLCLK = 0x0209
    [<Literal>]
    let WM_MOUSEWHEEL = 0x020A
    [<Literal>]
    let WM_XBUTTONDOWN = 0x020B
    [<Literal>]
    let WM_XBUTTONUP = 0x020C
    [<Literal>]
    let WM_XBUTTONDBLCLK = 0x020D
    [<Literal>]
    let WM_MOUSEHWHEEL = 0x020E

let WH_KEYBOARD_LL = 13
let WH_MOUSE_LL = 14
let WHEEL_DELTA = 120

// high-order
let XBUTTON1 = 0x0001
let XBUTTON2 = 0x0002

module Event =
    let MOUSEEVENTF_ABSOLUTE = 0x8000
    let MOUSEEVENTF_HWHEEL = 0x01000
    let MOUSEEVENTF_MOVE = 0x0001
    let MOUSEEVENTF_LEFTDOWN = 0x0002
    let MOUSEEVENTF_LEFTUP = 0x0004
    let MOUSEEVENTF_RIGHTDOWN = 0x0008
    let MOUSEEVENTF_RIGHTUP = 0x0010
    let MOUSEEVENTF_MIDDLEDOWN = 0x0020
    let MOUSEEVENTF_MIDDLEUP = 0x0040
    let MOUSEEVENTF_WHEEL = 0x0800
    let MOUSEEVENTF_XDOWN = 0x0080
    let MOUSEEVENTF_XUP = 0x0100

// https://msdn.microsoft.com/library/windows/desktop/ms644986.aspx
// http://www.pinvoke.net/default.aspx/Delegates/LowLevelMouseProc.html
type LowLevelMouseProc = delegate of nCode: int * wParam: nativeint * [<In>]lParam: MSLLHOOKSTRUCT -> nativeint

// https://msdn.microsoft.com/library/windows/desktop/ms644985.aspx
// http://pinvoke.net/default.aspx/Delegates/LowLevelKeyboardProc.html
type LowLevelKeyboardProc = delegate of nCode: int * wParam: nativeint * [<In>]lParam: KBDLLHOOKSTRUCT -> nativeint

[<DllImport("kernel32.dll")>]
extern uint32 GetCurrentThreadId()

// http://www.pinvoke.net/default.aspx/kernel32/GetModuleHandle.html
[<DllImport("kernel32.dll", SetLastError = true)>]
extern nativeint GetModuleHandle(string lpModuleName)

// http://www.pinvoke.net/default.aspx/user32/UnhookWindowsHookEx.html
// https://msdn.microsoft.com/library/windows/desktop/ms644993.aspx
[<DllImport("user32.dll", SetLastError = true)>]
extern bool UnhookWindowsHookEx(nativeint hhk)

// https://msdn.microsoft.com/library/windows/desktop/ms644974.aspx
// http://www.pinvoke.net/default.aspx/user32.callnexthookex
[<DllImport("user32.dll", EntryPoint = "CallNextHookEx", SetLastError = true)>]
extern nativeint CallNextHookExM(nativeint hhk, int32 nCode, nativeint wParam, [<In>]MSLLHOOKSTRUCT lParam)

[<DllImport("user32.dll", EntryPoint = "CallNextHookEx", SetLastError = true)>]
extern nativeint CallNextHookExK(nativeint hhk, int32 nCode, nativeint wParam, [<In>]KBDLLHOOKSTRUCT lParam)

// http://pinvoke.net/default.aspx/user32/SetWindowsHookEx.html
// https://msdn.microsoft.com/library/windows/desktop/ms644990.aspx
[<DllImport("user32.dll", EntryPoint = "SetWindowsHookEx", SetLastError = true)>]
extern nativeint SetWindowsHookExM(int idHook, LowLevelMouseProc proc, nativeint hMod, uint32 dwThreadId)

[<DllImport("user32.dll", EntryPoint = "SetWindowsHookEx", SetLastError = true)>]
extern nativeint SetWindowsHookExK(int idHook, LowLevelKeyboardProc proc, nativeint hMod, uint32 dwThreadId)


// https://msdn.microsoft.com/library/windows/desktop/ms646310.aspx
// http://pinvoke.net/default.aspx/user32/SendInput.html
[<DllImport("user32.dll", SetLastError = true)>]
extern uint32 SendInput(uint32 nInputs,
    [<MarshalAs(UnmanagedType.LPArray); In>]MINPUT[] pInputs, int cbSize)

[<DllImport("user32.dll", SetLastError = true)>]
extern void mouse_event(int32 dwFlags, int32 dx, int32 dy, int32 dwData, unativeint dwExtraInfo)

[<DllImport("user32.dll", SetLastError = false)>]
extern nativeint GetMessageExtraInfo()

module VKey =
    let VK_SHIFT = 0x10
    let VK_CONTROL = 0x11
    let VK_MENU = 0x12
    let VK_ESCAPE = 0x1B

// https://msdn.microsoft.com/ibrary/windows/desktop/ms646293.aspx
// http://www.pinvoke.net/default.aspx/user32.getasynckeystate
[<DllImport("user32.dll")>]
extern int16 GetAsyncKeyState(int32 vKey)

module CursorID =
    let OCR_NORMAL = 32512
    let OCR_IBEAM = 32513
    let OCR_HAND = 32649
    let OCR_SIZEALL = 32646
    let OCR_SIZENESW = 32643
    let OCR_SIZENS = 32645
    let OCR_SIZENWSE = 32642
    let OCR_SIZEWE = 32644
    let OCR_WAIT = 32514

// https://msdn.microsoft.com/library/windows/desktop/ms648391.aspx
// http://www.pinvoke.net/default.aspx/user32.loadcursor
[<DllImport("user32.dll")>]
extern nativeint LoadCursor(nativeint hInstance, nativeint lpCursorName)

let IMAGE_CURSOR = 2
let LR_DEFAULTSIZE = 0x00000040
let LR_SHARED = 0x00008000

// https://msdn.microsoft.com/library/windows/desktop/ms648045.aspx
// http://www.pinvoke.net/default.aspx/user32/LoadImage.html
[<DllImport("user32.dll", SetLastError = true)>]
extern nativeint LoadImage(nativeint hinst, nativeint lpszName, uint32 uType, int32 cxDesired, int32 cyDesired, uint32 fuLoad)

// https://msdn.microsoft.com/library/windows/desktop/ms648058.aspx
// http://www.pinvoke.net/default.aspx/user32.copyicon
[<DllImport("user32.dll")>]
extern nativeint CopyIcon(nativeint hIcon)

// https://msdn.microsoft.com/library/windows/desktop/ms648395.aspx
// http://www.pinvoke.net/default.aspx/user32/SetSystemCursor.html
[<DllImport("user32.dll")>]
extern bool SetSystemCursor(nativeint hCur, uint32 id)

// https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-destroycursor
[<DllImport("user32.dll")>]
extern bool DestroyCursor(nativeint hCursor)

let SPI_SETCURSORS = 0x0057

// https://msdn.microsoft.com/library/windows/desktop/ms724947.aspx
// http://www.pinvoke.net/default.aspx/user32.systemparametersinfo
[<DllImport("user32.dll", SetLastError = true)>]
extern bool SystemParametersInfo(uint32 uiAction, uint32 uiParam, nativeint pvParam, uint32 fWinIni)

// SPI_GETWHEELSCROLLCHARS: the characters scrolled by a notch of the horizontal wheel (WHEEL_PAGESCROLL:
// a page)
let SPI_GETWHEELSCROLLCHARS = 0x006Cu
let WHEEL_PAGESCROLL = 0xFFFFFFFFu

[<DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")>]
extern [<MarshalAs(UnmanagedType.Bool)>] bool SystemParametersInfoUInt(uint32 uiAction, uint32 uiParam, uint32& pvParam, uint32 fWinIni)

module RawInput =
    let WM_INPUT = 0x00ff
    let HWND_MESSAGE = IntPtr(-3)
    let RID_INPUT = 0x10000003u
    let MOUSE_MOVE_RELATIVE = 0us
    let MOUSE_MOVE_ABSOLUTE = 1us
    let RIM_TYPEMOUSE = 0u
    let HID_USAGE_PAGE_GENERIC = 0x01us
    let HID_USAGE_GENERIC_MOUSE = 0x02us
    let RIDEV_INPUTSINK = 0x00000100u
    let RIDEV_REMOVE = 0x00000001u

[<Struct; StructLayout(LayoutKind.Sequential)>]
type RAWINPUTDEVICE =
    val usUsagePage : uint16
    val usUsage     : uint16
    val dwFlags     : uint32
    val hwndTarget  : nativeint

    new(usup, usu, dwf, ht) = {usUsagePage = usup; usUsage = usu; dwFlags = dwf; hwndTarget = ht}

[<Struct; StructLayout(LayoutKind.Sequential)>]
type RAWINPUTHEADER =
    val dwType  : uint32
    val dwSize  : uint32
    val hDevice : nativeint
    val wParam  : nativeint

[<Struct; StructLayout(LayoutKind.Sequential)>]
type RAWMOUSE =
    val usFlags            : uint16
    val _alignment         : uint16  // the native button union is 4-byte aligned
    val usButtonFlags      : uint16
    val usButtonData       : uint16
    val ulRawButtons       : uint32
    val lLastX             : int
    val lLastY             : int
    val ulExtraInformation : uint32

[<Struct; StructLayout(LayoutKind.Sequential)>]
type RAWINPUT =
    val header : RAWINPUTHEADER
    val mouse  : RAWMOUSE

[<DllImport("user32.dll", SetLastError = true)>]
extern bool RegisterRawInputDevices([<MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1s); In>]RAWINPUTDEVICE[] pRawInputDevices, [<In>]uint32 uiNumDevices, [<In>]uint32 cbSize)

[<DllImport("user32.dll", SetLastError = true)>]
extern uint32 GetRawInputData([<In>]nativeint hRawInput, [<In>]uint32 uiCommand, [<Out>]nativeint pData, [<In; Out>]uint32& pcbSize, [<In>]uint32 cbSizeHeader)

[<DllImport("user32.dll", SetLastError = true)>]
extern nativeint WindowFromPoint(POINT point)

[<DllImport("user32.dll", SetLastError = true)>]
extern uint32 GetWindowThreadProcessId(nativeint hWnd, [<Out>]uint32& lpdwProcessId)

[<DllImport("kernel32.dll")>]
extern nativeint OpenProcess(uint32 dwDesiredAccess, bool bInheritHandle, uint32 dwProcessId)

[<DllImport("kernel32.dll")>]
extern bool CloseHandle(nativeint handle)

[<DllImport("psapi.dll", CharSet = CharSet.Ansi)>]
extern uint32 GetModuleBaseName(nativeint hWnd, nativeint hModule, [<MarshalAs(UnmanagedType.LPStr); Out>] System.Text.StringBuilder lpBaseName, uint32 nSize)

[<DllImport("psapi.dll")>]
extern uint32 GetModuleFileNameEx(nativeint hProcess, nativeint hModule, [<Out>] System.Text.StringBuilder lpBaseName, [<In>] [<MarshalAs(UnmanagedType.U4)>] int32 nSize)

// Unicode: the ANSI version (the default) would garble or truncate the paths it cannot encode
[<DllImport("kernel32.dll", SetLastError=true, CharSet = CharSet.Unicode)>]
extern bool QueryFullProcessImageName([<In>]nativeint hProcess, [<In>]int32 dwFlags, [<Out>]System.Text.StringBuilder lpExeName, int32& lpdwSize)

[<DllImport("user32.dll")>]
extern nativeint GetForegroundWindow()

// GA_ROOT (2): the top-level window of a child window
[<DllImport("user32.dll")>]
extern nativeint GetAncestor(nativeint hWnd, uint32 gaFlags)

[<DllImport("user32.dll", SetLastError = true)>]
extern [<MarshalAs(UnmanagedType.Bool)>] bool GetCursorPos(POINT& lpPoint);

// The apps (UWP and the packaged programs) known by their AUMID (Application User Model ID):
// Host.appIdOfProcess, Host.appIdOfFrame, Apps

// ERROR_SUCCESS (0), or e.g. APPMODEL_ERROR_NO_APPLICATION (15703: not a packaged process). The
// length counts the null at the end. PROCESS_QUERY_LIMITED_INFORMATION is enough.
[<DllImport("kernel32.dll", CharSet = CharSet.Unicode)>]
extern int32 GetApplicationUserModelId(nativeint hProcess, uint32& applicationUserModelIdLength, [<Out>]System.Text.StringBuilder applicationUserModelId)

let APPLICATION_USER_MODEL_ID_MAX_LENGTH = 130

// The packages of a family: with no buffers, ERROR_INSUFFICIENT_BUFFER (122) with their count and
// the length of the buffer of their full names (in chars)
[<DllImport("kernel32.dll", CharSet = CharSet.Unicode)>]
extern int32 GetPackagesByPackageFamily(string packageFamilyName, uint32& count, nativeint packageFullNames, uint32& bufferLength, nativeint buffer)

// The folder of a package (its length in chars, with the null)
[<DllImport("kernel32.dll", CharSet = CharSet.Unicode)>]
extern int32 GetPackagePathByFullName(string packageFullName, uint32& pathLength, [<Out>]System.Text.StringBuilder path)

[<DllImport("user32.dll", CharSet = CharSet.Unicode)>]
extern int32 GetClassName(nativeint hWnd, [<Out>]System.Text.StringBuilder lpClassName, int32 nMaxCount)

// The class a window is of (e.g. ScrollBar for a superclass of it: WindowsForms10.ScrollBar...)
[<DllImport("user32.dll", CharSet = CharSet.Unicode)>]
extern uint32 RealGetWindowClass(nativeint hwnd, [<Out>]System.Text.StringBuilder ptszClassName, uint32 cchClassNameMax)

[<DllImport("user32.dll", CharSet = CharSet.Unicode)>]
extern nativeint FindWindowEx(nativeint hWndParent, nativeint hWndChildAfter, string lpszClass, string lpszWindow)

// An IPropertyStore (its pointer, released by Marshal.Release)
[<DllImport("shell32.dll")>]
extern int32 SHGetPropertyStoreForWindow(nativeint hwnd, Guid& riid, nativeint& ppv)

[<DllImport("ole32.dll")>]
extern int32 PropVariantClear(nativeint pvar)

type EnumWindowsProc = delegate of hWnd: nativeint * lParam: nativeint -> bool

[<DllImport("user32.dll")>]
extern [<MarshalAs(UnmanagedType.Bool)>] bool EnumWindows(EnumWindowsProc lpEnumFunc, nativeint lParam)

[<DllImport("user32.dll")>]
extern [<MarshalAs(UnmanagedType.Bool)>] bool IsWindowVisible(nativeint hWnd)

[<DllImport("user32.dll", CharSet = CharSet.Unicode)>]
extern int32 GetWindowTextLength(nativeint hWnd)

[<DllImport("user32.dll", CharSet = CharSet.Unicode)>]
extern int32 GetWindowText(nativeint hWnd, [<Out>]System.Text.StringBuilder lpString, int32 nMaxCount)

// GW_OWNER (4)
[<DllImport("user32.dll")>]
extern nativeint GetWindow(nativeint hWnd, uint32 uCmd)

// The desktop window of the shell (Program Manager)
[<DllImport("user32.dll")>]
extern nativeint GetShellWindow()

// GWL_EXSTYLE (-20)
[<DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")>]
extern nativeint GetWindowLongPtr(nativeint hWnd, int32 nIndex)

let WS_EX_TOOLWINDOW = 0x80L
let WS_EX_APPWINDOW = 0x40000L

// The rectangle of a window on the screen (physical coordinates, W10Wheel being per-monitor DPI aware)
[<DllImport("user32.dll")>]
extern [<MarshalAs(UnmanagedType.Bool)>] bool GetWindowRect(nativeint hWnd, RECT& lpRect)

// A window's rectangles on the screen (GetWindowInfo): rcClient, its client area (where its
// children are shown), right and bottom out of it, its left the smaller for a right-to-left window
// too (ClientToScreen gives the right edge of a mirrored window: WS_EX_LAYOUTRTL)
[<Struct; StructLayout(LayoutKind.Sequential)>]
type WINDOWINFO =
    val mutable cbSize: uint32
    val mutable rcWindow: RECT
    val mutable rcClient: RECT
    val mutable dwStyle: uint32
    val mutable dwExStyle: uint32
    val mutable dwWindowStatus: uint32
    val mutable cxWindowBorders: uint32
    val mutable cyWindowBorders: uint32
    val mutable atomWindowType: uint16
    val mutable wCreatorVersion: uint16

[<DllImport("user32.dll")>]
extern [<MarshalAs(UnmanagedType.Bool)>] bool GetWindowInfo(nativeint hWnd, WINDOWINFO& pwi)
// GWL_STYLE (-16): a scroll bar of the window (WS_HSCROLL: shown), disabled (WS_DISABLED); of a
// ScrollBar control: vertical (SBS_VERT), a size box or grip (SBS_SIZEBOX, SBS_SIZEGRIP: at the
// corner of a window, no scroll bar), else horizontal
let WS_HSCROLL = 0x00100000L
let WS_DISABLED = 0x08000000L
let SBS_VERT = 0x0001L
let SBS_SIZEBOX = 0x0008L
let SBS_SIZEGRIP = 0x0010L

// WM_HSCROLL and its requests (SB_LINELEFT, SB_LINERIGHT, SB_PAGELEFT, SB_PAGERIGHT, SB_ENDSCROLL)
let WM_HSCROLL = 0x0114u
let SB_LINELEFT = 0n
let SB_LINERIGHT = 1n
let SB_PAGELEFT = 2n
let SB_PAGERIGHT = 3n
let SB_ENDSCROLL = 8n

// DWMWA_CLOAKED (14): not 0 if the window is cloaked (e.g. a suspended UWP app, or on another
// virtual desktop)
[<DllImport("dwmapi.dll")>]
extern int32 DwmGetWindowAttribute(nativeint hwnd, uint32 dwAttribute, uint32& pvAttribute, uint32 cbAttribute)

// The item of a parsing name (e.g. shell:AppsFolder\<AUMID>): a PIDL freed by Marshal.FreeCoTaskMem
[<DllImport("shell32.dll", CharSet = CharSet.Unicode)>]
extern int32 SHParseDisplayName(string pszName, nativeint pbc, nativeint& ppidl, uint32 sfgaoIn, nativeint psfgaoOut)

[<Struct; StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)>]
type SHFILEINFO =
    val mutable hIcon: nativeint
    val mutable iIcon: int32
    val mutable dwAttributes: uint32
    [<MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)>] val mutable szDisplayName: string
    [<MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)>] val mutable szTypeName: string

let SHGFI_ICON = 0x100u
let SHGFI_DISPLAYNAME = 0x200u
let SHGFI_SMALLICON = 0x1u
let SHGFI_PIDL = 0x8u

// Of a PIDL (SHGFI_PIDL) or a path: 0 if it fails. An icon got (SHGFI_ICON) is destroyed by
// DestroyIcon.
[<DllImport("shell32.dll", EntryPoint = "SHGetFileInfoW", CharSet = CharSet.Unicode)>]
extern nativeint SHGetFileInfoPidl(nativeint pidl, uint32 dwFileAttributes, SHFILEINFO& psfi, uint32 cbFileInfo, uint32 uFlags)

[<DllImport("shell32.dll", EntryPoint = "SHGetFileInfoW", CharSet = CharSet.Unicode)>]
extern nativeint SHGetFileInfoPath(string pszPath, uint32 dwFileAttributes, SHFILEINFO& psfi, uint32 cbFileInfo, uint32 uFlags)

[<DllImport("user32.dll")>]
extern [<MarshalAs(UnmanagedType.Bool)>] bool DestroyIcon(nativeint hIcon)

// The caret and the anchor (of a Shift selection) of a list box (SettingsPage.AddList):
// LB_GETCARETINDEX (0x19F), LB_SETCARETINDEX (0x19E), LB_SETANCHORINDEX (0x19C)
[<DllImport("user32.dll")>]
extern nativeint SendMessage(nativeint hWnd, uint32 msg, nativeint wParam, nativeint lParam)

// The file of new properties (Properties.NewFile)
let GENERIC_WRITE = 0x40000000u
let DELETE = 0x00010000u
let CREATE_NEW = 1u
let FILE_ATTRIBUTE_NORMAL = 0x80u
let ERROR_FILE_EXISTS = 80
let ERROR_ALREADY_EXISTS = 183
let FILE_DISPOSITION_INFO_CLASS = 4

// https://learn.microsoft.com/windows/win32/api/fileapi/nf-fileapi-createfilew
[<DllImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, CharSet = CharSet.Unicode)>]
extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string lpFileName, uint32 dwDesiredAccess, uint32 dwShareMode, nativeint lpSecurityAttributes, uint32 dwCreationDisposition, uint32 dwFlagsAndAttributes, nativeint hTemplateFile)

// https://learn.microsoft.com/windows/win32/api/fileapi/nf-fileapi-setfileinformationbyhandle
// FILE_DISPOSITION_INFO: a BOOLEAN (DeleteFile)
[<DllImport("kernel32.dll", SetLastError = true)>]
extern [<MarshalAs(UnmanagedType.Bool)>] bool SetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle hFile, int32 FileInformationClass, byte& lpFileInformation, uint32 dwBufferSize)

// The resume and the unlock (SessionEvents)
let DEVICE_NOTIFY_WINDOW_HANDLE = 0u
let NOTIFY_FOR_THIS_SESSION = 0u

// https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-registersuspendresumenotification
[<DllImport("user32.dll", SetLastError = true)>]
extern nativeint RegisterSuspendResumeNotification(nativeint hRecipient, uint32 flags)

[<DllImport("user32.dll", SetLastError = true)>]
extern [<MarshalAs(UnmanagedType.Bool)>] bool UnregisterSuspendResumeNotification(nativeint handle)

// https://learn.microsoft.com/windows/win32/api/wtsapi32/nf-wtsapi32-wtsregistersessionnotification
[<DllImport("wtsapi32.dll", SetLastError = true)>]
extern [<MarshalAs(UnmanagedType.Bool)>] bool WTSRegisterSessionNotification(nativeint hWnd, uint32 dwFlags)

[<DllImport("wtsapi32.dll", SetLastError = true)>]
extern [<MarshalAs(UnmanagedType.Bool)>] bool WTSUnRegisterSessionNotification(nativeint hWnd)

[<DllImport("user32.dll", SetLastError = true)>]
extern [<MarshalAs(UnmanagedType.Bool)>] bool PostMessage(nativeint hWnd, uint32 Msg, nativeint wParam, nativeint lParam)

// The message loop of the input thread (InputThread)
// https://learn.microsoft.com/windows/win32/api/winuser/ns-winuser-msg
[<Struct; StructLayout(LayoutKind.Sequential)>]
type MSG =
    val mutable hwnd: nativeint
    val mutable message: uint32
    val mutable wParam: nativeint
    val mutable lParam: nativeint
    val mutable time: uint32
    val mutable pt: POINT
    val mutable lPrivate: uint32

// -1 on an error, 0 for WM_QUIT
[<DllImport("user32.dll", SetLastError = true)>]
extern int GetMessage(MSG& lpMsg, nativeint hWnd, uint32 wMsgFilterMin, uint32 wMsgFilterMax)

[<DllImport("user32.dll")>]
extern [<MarshalAs(UnmanagedType.Bool)>] bool TranslateMessage(MSG& lpMsg)

[<DllImport("user32.dll")>]
extern nativeint DispatchMessage(MSG& lpMsg)

[<DllImport("user32.dll", SetLastError = true)>]
extern [<MarshalAs(UnmanagedType.Bool)>] bool PostThreadMessage(uint32 idThread, uint32 Msg, nativeint wParam, nativeint lParam)

// A wait that handles no message (the waits of .NET on an STA thread can: see InputThread.invoke).
// WAIT_OBJECT_0 (0) if the object was signaled.
[<DllImport("kernel32.dll")>]
extern uint32 WaitForSingleObject(nativeint hHandle, uint32 dwMilliseconds)

// The window of the commands (W10Message): a window class of its own, its name fixed (WinForms adds
// its own prefix to a class name, NativeWindow cannot make it)
type WndProc = delegate of nativeint * uint32 * nativeint * nativeint -> nativeint

// https://learn.microsoft.com/windows/win32/api/winuser/ns-winuser-wndclassexw
[<Struct; StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)>]
type WNDCLASSEX =
    val mutable cbSize: uint32
    val mutable style: uint32
    val mutable lpfnWndProc: WndProc
    val mutable cbClsExtra: int32
    val mutable cbWndExtra: int32
    val mutable hInstance: nativeint
    val mutable hIcon: nativeint
    val mutable hCursor: nativeint
    val mutable hbrBackground: nativeint
    val mutable lpszMenuName: string
    val mutable lpszClassName: string
    val mutable hIconSm: nativeint

// 0 if it failed
[<DllImport("user32.dll", EntryPoint = "RegisterClassExW", SetLastError = true, CharSet = CharSet.Unicode)>]
extern uint16 RegisterClassEx(WNDCLASSEX& lpwcx)

[<DllImport("user32.dll", EntryPoint = "CreateWindowExW", SetLastError = true, CharSet = CharSet.Unicode)>]
extern nativeint CreateWindowEx(uint32 dwExStyle, string lpClassName, string lpWindowName, uint32 dwStyle, int32 x, int32 y, int32 nWidth, int32 nHeight, nativeint hWndParent, nativeint hMenu, nativeint hInstance, nativeint lpParam)

[<DllImport("user32.dll", SetLastError = true)>]
extern [<MarshalAs(UnmanagedType.Bool)>] bool DestroyWindow(nativeint hWnd)

[<DllImport("user32.dll", EntryPoint = "DefWindowProcW")>]
extern nativeint DefWindowProc(nativeint hWnd, uint32 msg, nativeint wParam, nativeint lParam)

// 0 if it failed
[<DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", SetLastError = true, CharSet = CharSet.Unicode)>]
extern uint32 RegisterWindowMessage(string lpString)

// MSGFLT_ALLOW (1): the message from processes of a lower integrity too (UIPI)
[<DllImport("user32.dll", SetLastError = true)>]
extern [<MarshalAs(UnmanagedType.Bool)>] bool ChangeWindowMessageFilterEx(nativeint hwnd, uint32 message, uint32 action, nativeint pChangeFilterStruct)

// 0 if it failed or timed out
[<DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", SetLastError = true)>]
extern nativeint SendMessageTimeout(nativeint hWnd, uint32 Msg, nativeint wParam, nativeint lParam, uint32 fuFlags, uint32 uTimeout, nativeint& lpdwResult)

// A sound in memory (pszSound: a WAV file image, SND_MEMORY), played asynchronously (SND_ASYNC): its
// memory must stay valid while it plays. With IntPtr.Zero, the sound playing is stopped.
let SND_ASYNC = 0x0001u
let SND_NODEFAULT = 0x0002u
let SND_MEMORY = 0x0004u

[<DllImport("winmm.dll", EntryPoint = "PlaySoundW")>]
extern [<MarshalAs(UnmanagedType.Bool)>] bool PlaySound(nativeint pszSound, nativeint hmod, uint32 fdwSound)

// A file operation of the shell (SHFileOperation): FO_DELETE with FOF_ALLOWUNDO moves to the Recycle
// Bin. Declared with the default packing (that of the 64-bit shellapi.h; the 32-bit one is packed
// on 1 byte): the members after fFlags are left 0, as they are read with either packing. Read back
// (fAnyOperationsAborted) only in a 64-bit process: the 32-bit one has it 2 bytes before.
let FO_DELETE = 3u
let FOF_SILENT = 0x0004us
let FOF_NOCONFIRMATION = 0x0010us
let FOF_ALLOWUNDO = 0x0040us
let FOF_NOERRORUI = 0x0400us

[<Struct; StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)>]
type SHFILEOPSTRUCT =
    val mutable hwnd: nativeint
    val mutable wFunc: uint32
    // Each path ended by a null, the list by another null
    val mutable pFrom: string
    val mutable pTo: string
    val mutable fFlags: uint16
    val mutable fAnyOperationsAborted: int32
    val mutable hNameMappings: nativeint
    val mutable lpszProgressTitle: string

// 0 if it succeeded
[<DllImport("shell32.dll", EntryPoint = "SHFileOperationW", CharSet = CharSet.Unicode)>]
extern int32 SHFileOperation(SHFILEOPSTRUCT& lpFileOp)
