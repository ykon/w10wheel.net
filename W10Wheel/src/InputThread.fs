module InputThread

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The thread of the input: the low-level hooks, the double trigger's wait (its timer), RawInput
// (its window) and all the state of the triggers. Apart from the UI thread (the tray icon, the
// menu, the dialogs, the properties files), so that nothing done there holds the hooks: Windows
// waits for a hook at each input event (the cursor does not move meanwhile), and passes the event
// on without it after LowLevelHooksTimeout (200 ms here), or removes it. The settings dialog takes
// about 0.4 s to be made the first time. The sender keeps its own thread (Windows).
//
// The rule: the state of the input is changed on this thread only, its settings included. It runs
// the hooks' calls, the timer and RawInput itself; anything else is asked by the UI thread
// (invoke), which waits for it. So the two never change that state at the same time, with no lock,
// and what runs here reads it as one state (e.g. several settings, never some changed and not the
// others of the same step): the UI thread only reads it (Volatile) meanwhile. This thread never
// waits for the UI thread (what it has the UI thread do is posted, postUI), so they cannot wait for
// each other.
//
// Not started (the tests, and the start of Program.main before start), or stopped (the exit): all
// runs on the calling thread, as before.

open System
open System.Collections.Concurrent
open System.Diagnostics
open System.Runtime.InteropServices
open System.Runtime.ExceptionServices
open System.Threading
open System.Windows.Forms

let private WM_QUIT = 0x0012u
let private WM_APP_INVOKE = 0x8000 + 0x10
let private HWND_MESSAGE = nativeint -3
let private WAIT_OBJECT_0 = 0u
// How often invoke tells the input thread again while it waits (see invoke)
let private WAKE_RETRY_MS = 100u

// What the UI thread has asked (invoke), run in order
let private queue = ConcurrentQueue<unit -> unit>()

// A message-only window of this thread: told (WM_APP_INVOKE) when something is queued
type private InvokeWindow() =
    inherit NativeWindow()

    member self.Create () =
        self.CreateHandle(CreateParams(Parent = HWND_MESSAGE))

    override self.WndProc(m: Message byref): unit =
        if m.Msg = WM_APP_INVOKE then
            let mutable f = Unchecked.defaultof<unit -> unit>
            while queue.TryDequeue(&f) do
                f ()
        else
            base.WndProc(&m)

let mutable private thread: Thread = null
let mutable private threadId = 0u
let mutable private window: InvokeWindow = Unchecked.defaultof<InvokeWindow>
// stop has been called: the WM_QUIT of this thread is its, the loop ends
let private stopping = ref false
// The thread has ended (stop): invoke runs on the calling thread
let private stopped = ref false
// The UI thread, to post to (postUI)
let mutable private ui: SynchronizationContext = null

// Whether this is the input thread (true if it has not been started, or has been stopped: then all
// runs on the calling thread)
let isInputThread (): bool =
    isNull thread || Volatile.Read(&stopped.contents) || Thread.CurrentThread = thread

// For the debug builds: what changes the state of the input runs on the input thread
let assertInputThread (what: string) =
    Debug.Assert(isInputThread (), what + ": not on the input thread")

// f run on the input thread, the calling thread waiting for it (its result, or its exception
// thrown again here). At once if this is the input thread. The wait handles no message
// (WaitForSingleObject): the UI thread does nothing else meanwhile (no click of the menu or the
// dialogs is handled in the middle of another), and the input thread never waits for it.
let invoke (f: unit -> 'T): 'T =
    if isInputThread () then
        f ()
    else
        let result = ref Unchecked.defaultof<'T>
        let error: ExceptionDispatchInfo ref = ref null
        use finished = new ManualResetEvent(false)
        queue.Enqueue(fun () ->
            try
                try
                    result.Value <- f ()
                with e ->
                    error.Value <- ExceptionDispatchInfo.Capture(e)
            finally
                finished.Set() |> ignore)
        let wake () =
            WinAPI.PostMessage(window.Handle, uint32 WM_APP_INVOKE, IntPtr.Zero, IntPtr.Zero) |> ignore
        wake ()
        // The wake sent again while f has not run: it is lost if PostMessage fails (the queue of the
        // input thread full, while it takes no message). f stays queued, not canceled (a change half
        // made would not be undone): it runs at the next wake, once the input thread takes its
        // messages again. Sent again while f runs too: the queue is empty then, nothing more is run.
        let handle = finished.SafeWaitHandle.DangerousGetHandle()
        while WinAPI.WaitForSingleObject(handle, WAKE_RETRY_MS) <> WAIT_OBJECT_0 do
            if Volatile.Read(&stopped.contents) then
                // The input thread has ended (its loop failed, see loop): what it has not run
                // runs here, as all does from now on (isInputThread)
                let mutable g = Unchecked.defaultof<unit -> unit>
                while queue.TryDequeue(&g) do
                    g ()
            else
                wake ()
        match error.Value with
        | null -> result.Value
        | e ->
            e.Throw()
            Unchecked.defaultof<'T>

// f run later on the input thread, not waited for: what another thread has found (e.g. the ID of a
// device: Devices), never the UI thread's changes (invoke). At once if it has not been started (the
// tests), not at all once it has been stopped. The wake may be lost (see invoke): f runs at the next one.
let post (f: unit -> unit): unit =
    if isNull thread then
        f ()
    elif not (Volatile.Read(&stopped.contents)) then
        queue.Enqueue(fun () ->
            try f () with e -> Debug.WriteLine("InputThread.post: " + e.ToString()))
        WinAPI.PostMessage(window.Handle, uint32 WM_APP_INVOKE, IntPtr.Zero, IntPtr.Zero) |> ignore

// f run later on the UI thread (from the message loop), not waited for: what the input thread has
// it do (e.g. a command received by the hook). At once if there is no UI thread to post to (not
// started: the tests).
let postUI (f: unit -> unit) =
    match ui with
    | null -> f ()
    | context -> context.Post((fun _ -> f ()), null)

// GetMessage, not Application.Run: Application.Exit on the UI thread ends the message loops of
// WinForms, and posts WM_QUIT to their threads. Only stop ends this one: another WM_QUIT is ignored.
let private loop () =
    let mutable msg = WinAPI.MSG()
    let mutable running = true
    while running do
        match WinAPI.GetMessage(&msg, IntPtr.Zero, 0u, 0u) with
        | -1 ->
            Debug.WriteLine("InputThread: GetMessage failed: " + Marshal.GetLastPInvokeErrorMessage())
            running <- false
        | 0 ->
            if Volatile.Read(&stopping.contents) then
                running <- false
            else
                Debug.WriteLine("InputThread: WM_QUIT ignored")
        | _ ->
            WinAPI.TranslateMessage(&msg) |> ignore
            WinAPI.DispatchMessage(&msg) |> ignore

// Started on the UI thread (Program.main), before anything is done on the input thread: init runs
// on it first (e.g. the windows it needs), waited for, and its exception thrown again here. An STA
// thread, as WinForms needs for its windows (NativeWindow, the timer); it does not wait on .NET.
let start (init: unit -> unit) =
    ui <- new WindowsFormsSynchronizationContext()
    use ready = new ManualResetEventSlim(false)
    let error: ExceptionDispatchInfo ref = ref null
    let t =
        new Thread((fun () ->
            try
                try
                    threadId <- WinAPI.GetCurrentThreadId()
                    let w = new InvokeWindow()
                    w.Create()
                    window <- w
                    init ()
                with e ->
                    error.Value <- ExceptionDispatchInfo.Capture(e)
            finally
                ready.Set()
            if isNull error.Value then
                loop ()
                // Ended by stop, or failed (GetMessage): from now on all runs on the calling thread,
                // also what invoke had queued and waits for (see there)
                Volatile.Write(stopped, true)),
            IsBackground = true, Name = "W10Wheel input")
    t.SetApartmentState(ApartmentState.STA)
    thread <- t
    t.Start()
    ready.Wait()
    match error.Value with
    | null -> ()
    | e -> e.Throw()

// At the exit (Program.procExit), after what the exit does on the input thread: its loop ends and
// it is waited for (2 s at most). Its windows and hooks go with it. From then on, all runs on the
// calling thread: stopped is set by the thread when its loop has ended (start), not here. Not
// ended in time, it may still be running something (e.g. a hook's call): what is asked after is
// still run there (invoke), not beside it.
let stop () =
    if not (isNull thread) && not (Volatile.Read(&stopped.contents)) then
        Volatile.Write(stopping, true)
        WinAPI.PostThreadMessage(threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero) |> ignore
        if not (thread.Join(2000)) then
            Debug.WriteLine("InputThread: not ended")
