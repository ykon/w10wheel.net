module Windows

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

open System
open System.Collections.Concurrent
open System.Collections.Generic
open System.Diagnostics
open System.Runtime.InteropServices
open System.Threading
open Microsoft.FSharp.NativeInterop
open System.Windows.Forms

open Mouse

type HookInfo = WinAPI.MSLLHOOKSTRUCT
type KHookInfo = WinAPI.KBDLLHOOKSTRUCT

let private MINPUT_SIZE = Marshal.SizeOf(typeof<WinAPI.MINPUT>)
// (Pause generation when queued, inputs): see sendUnlessPaused
let private inputQueue = new BlockingCollection<int * WinAPI.MINPUT[]>()

// Interval between the inputs of one batch (the down and up of a resent click).
// If they are sent in a single SendInput call, they arrive at the same moment, and
// tools that remap injected input (e.g. X-Mouse Button Control) may miss the up,
// leaving the remapped button pressed.
let private BATCH_INPUT_INTERVAL_MS = 10

// When the last down sent alone (resent or remapped) was sent (Stopwatch.GetTimestamp). Under sendLock.
let mutable private lastDownSent = 0L

// An up sent alone is also at least BATCH_INPUT_INTERVAL_MS after its down: both can be queued
// together (e.g. the double trigger's button released just after pollTimeout, before WM_TIMER).
// Counted from the last down sent alone, of any button: its own is not later.
let rec private waitAfterDown () =
    let left = float BATCH_INPUT_INTERVAL_MS - Stopwatch.GetElapsedTime(lastDownSent).TotalMilliseconds
    if left > 0.0 then
        Thread.Sleep(int (ceil left))
        waitAfterDown ()

// Held while a batch is being sent (by the sender thread only, see closeInput)
let private sendLock = new Object()

// Set at exit (beginClose): no more inputs are sent but the ups (single), so that no button is
// left pressed by a down resent before
let private closing = ref false

// The rest of a batch (the up) whose down was sent but which could not be sent even with
// retries. It is tried again before the next batch, periodically while nothing is queued
// (see senderThread) and at exit, so that the button is not left pressed.
let private unsent: WinAPI.MINPUT[] ref = ref null

let private sendOne (input: WinAPI.MINPUT): bool =
    Host.sendInput input

let private hasFlags (flags: int) (input: WinAPI.MINPUT): bool =
    (input.mi.dwFlags &&& uint32 flags) <> 0u

let private isUp =
    hasFlags (WinAPI.Event.MOUSEEVENTF_LEFTUP ||| WinAPI.Event.MOUSEEVENTF_RIGHTUP |||
              WinAPI.Event.MOUSEEVENTF_MIDDLEUP ||| WinAPI.Event.MOUSEEVENTF_XUP)

let private isDown =
    hasFlags (WinAPI.Event.MOUSEEVENTF_LEFTDOWN ||| WinAPI.Event.MOUSEEVENTF_RIGHTDOWN |||
              WinAPI.Event.MOUSEEVENTF_MIDDLEDOWN ||| WinAPI.Event.MOUSEEVENTF_XDOWN)

// Not 0: the dwExtraInfo of most inputs, which would be taken for ours
let private createRandomNumber (): uint32 =
    uint32 (Random.Shared.Next(1, Int32.MaxValue))

let private resendTag = createRandomNumber()
// Not the same as resendTag: a click would be taken for another resend (see isResendInfo)
let private resendClickTag =
    let rec loop () =
        match createRandomNumber() with
        | n when n = resendTag -> loop ()
        | n -> n
    loop ()
// Distinct tag for remapped button events (ignored by scroll triggers and remap itself)
let private remapTag =
    let rec loop () =
        match createRandomNumber() with
        | n when n = resendTag || n = resendClickTag -> loop ()
        | n -> n
    loop ()

// The kind of a resent input, its physical source button, and the ID of the physical press it is
// for, in the upper half of dwExtraInfo (resendTag in the lower half): see dropResent. In a 32-bit
// process dwExtraInfo has only the tag (not distinguished).
[<RequireQualifiedAccess>]
type private ResendKind =
    | Plain   // passed as is (e.g. a down and up pair)
    | Down    // a down resent alone (its up comes later)
    | Release // the up resent for a down resent alone

let private kindBits (kind: ResendKind): uint64 =
    match kind with
    | ResendKind.Plain -> 0UL
    | ResendKind.Down -> 1UL
    | ResendKind.Release -> 2UL

let private PRESS_ID_MASK = 0xFFFFF

// The kind, source physical button, and press in the upper half of dwExtraInfo (see resendExtra):
// None for invalid kind bits or source button (not W10Wheel's: passed as the others)
let private decodeKind (extra: uint64): (ResendKind * int * int) option =
    let upper = extra >>> 32
    let id = int (upper &&& uint64 PRESS_ID_MASK)
    let srcButton = int ((upper >>> 20) &&& 0xFUL)
    if srcButton >= Remap.BUTTON_COUNT then
        None
    else
        match upper >>> 24 with
        | 0UL -> Some(ResendKind.Plain, srcButton, id)
        | 1UL -> Some(ResendKind.Down, srcButton, id)
        | 2UL -> Some(ResendKind.Release, srcButton, id)
        | _ -> None

// The kind, source button, and press of an input resent alone (see resendExtra / remapExtra):
// None for the others, and in a 32-bit process (no kind)
let private inputResendKind (input: WinAPI.MINPUT): (ResendKind * int * int) option =
    let extra = input.mi.dwExtraInfo.ToUInt64()
    let tag = extra &&& 0xFFFFFFFFUL
    if IntPtr.Size = 8 && (tag = uint64 resendTag || tag = uint64 remapTag) then
        decodeKind extra
    else
        None

// More presses than a sender held back that long could have queued
let private MAX_RELEASES_QUEUED = 16

// The presses of downs sent alone (resent or remapped) that have not yet had their Release sent,
// by physical source button (0..4), for dropping unmatched releases and for the exit. Under sendLock.
// Those released by their physical up (takeResentDownPassed) stay until the oldest are forgotten (past
// MAX_RELEASES_QUEUED): no Release is queued for them.
let private sentDownIds = Array.init Remap.BUTTON_COUNT (fun _ -> List<int>())

let private recordSentDown (input: WinAPI.MINPUT) =
    match inputResendKind input with
    | Some(ResendKind.Down, srcButton, id) ->
        let ids = sentDownIds.[srcButton]
        ids.Remove(id) |> ignore
        ids.Add(id)
        while ids.Count > MAX_RELEASES_QUEUED do
            ids.RemoveAt(0)
    | _ -> ()

// Wheel events are not sent while paused, nor if Pause has been turned on (or the state
// initialized) since they were queued (generation changed): W10Wheel does not scroll then.
// Not checked under a lock: SendInput waits for the low-level hooks (on the input thread, where
// Pause is switched), so the check and the send cannot be made one step with the switch. The resent
// downs and ups are checked by the hook instead, which sees them in the order the application gets
// them (see dropResent). While paused the hook is removed: the downs sent alone are not sent then
// (sendBatch), their ups are only if they were.
let private sendUnlessPaused (generation: int) (input: WinAPI.MINPUT): bool =
    if Ctx.isPaused() || Ctx.getPauseGeneration() <> generation then
        Debug.WriteLine("sendBatch: dropped (Pause)")
        false
    else
        sendOne input

let private sendWithRetry (input: WinAPI.MINPUT): bool =
    let rec loop n =
        if sendOne input then
            true
        elif n > 0 then
            Thread.Sleep(BATCH_INPUT_INTERVAL_MS)
            loop (n - 1)
        else
            Debug.WriteLine("SendInput failed")
            false
    loop 3

// Sends the inputs in order (with retries if withRetry); returns the ones that could not be
// sent (null if all were sent)
let private sendInOrder (withRetry: bool) (inputs: WinAPI.MINPUT[]): WinAPI.MINPUT[] =
    let send = if withRetry then sendWithRetry else sendOne
    let rec loop i =
        if i >= inputs.Length then
            null
        else
            if i > 0 then Thread.Sleep(BATCH_INPUT_INTERVAL_MS)
            if send inputs.[i] then loop (i + 1) else inputs.[i..]
    loop 0

// The ups of the downs sent alone are sent here only, at exit too (closeOnSender). One tried before
// is not waited for: no down is sent alone while an up is unsent (sendBatch).
let private retryUnsent (withRetry: bool) =
    match unsent.Value with
    | null -> ()
    | rest ->
        waitAfterDown ()
        Volatile.Write(unsent, sendInOrder withRetry rest)

let private addUnsent (rest: WinAPI.MINPUT[]) =
    match rest with
    | null -> ()
    | _ ->
        Volatile.Write(unsent,
            match unsent.Value with
            | null -> rest
            | earlier -> Array.append earlier rest)

// Sends ups after the unsent ones (in order, with retries); the rest stays unsent
let private sendUps (ups: WinAPI.MINPUT[]) =
    addUnsent ups
    retryUnsent true

let private isSingleUp (msgs: WinAPI.MINPUT[]) =
    msgs.Length = 1 && isUp msgs.[0]

// At exit, an up for a down resent or remapped earlier is still sent. But it is sent after the
// hooks are removed (when the mark of closeInput comes, see closeOnSender), and nothing drops the
// up for a down that was not sent (see dropResent): it is sent only if that down was, or it would
// be an up without a down (e.g. a right up opens a context menu).
let private isSendableAtExit (msgs: WinAPI.MINPUT[]) =
    isSingleUp msgs &&
        match inputResendKind msgs.[0] with
        | Some(ResendKind.Release, srcButton, id) -> sentDownIds.[srcButton].Contains(id)
        | _ -> true

let private sendBatch (generation: int) (msgs: WinAPI.MINPUT[]) = lock sendLock (fun () ->
    if Volatile.Read(&closing.contents) then
        // At exit: an up for a down resent earlier is still sent, after the unsent ones, when the
        // mark of closeInput comes (closeOnSender)
        if isSendableAtExit msgs then
            match inputResendKind msgs.[0] with
            | Some(ResendKind.Release, srcButton, id) -> sentDownIds.[srcButton].Remove(id) |> ignore
            | _ -> ()
            addUnsent msgs
        else
            Debug.WriteLine("sendBatch: dropped (closing)")
    else
        // Without retries here: while SendInput keeps failing, retrying before every
        // batch (wheel events while scrolling) would make the queue fall behind
        retryUnsent false

        match msgs.Length with
        | 0 -> ()
        | 1 when isUp msgs.[0] ->
            // An up for a down resent or remapped earlier: only sent if its down was sent,
            // or the application would receive a lone up.
            match inputResendKind msgs.[0] with
            | Some(ResendKind.Release, srcButton, id) when not (sentDownIds.[srcButton].Remove(id)) ->
                Debug.WriteLine("sendBatch: dropped an up (down not sent)")
            | _ -> sendUps msgs
        | 1 when isDown msgs.[0] ->
            // A down sent alone (its up comes later). Not before unsent ups: they would be
            // sent after it, releasing it. Its up is then dropped by sendBatch / dropResent.
            if not (isNull unsent.Value) then
                Debug.WriteLine("sendBatch: dropped a down (unsent ups)")
            // Paused (as at the exit, see closing): the mouse hook is removed, it would not drop it
            // (dropResent) if its physical up has passed already, and nothing would release it
            elif Ctx.isPaused() then
                Debug.WriteLine("sendBatch: dropped a down (Pause)")
            elif sendOne msgs.[0] then
                lastDownSent <- Stopwatch.GetTimestamp()
                recordSentDown msgs.[0]
            else
                Debug.WriteLine("sendBatch: SendInput failed (down)")
        | 1 -> sendUnlessPaused generation msgs.[0] |> ignore
        | _ when not (isNull unsent.Value) ->
            // Ups are still not sent: do not press another button, it could not be released
            // either, and the old ups would be sent after the new click
            Debug.WriteLine("sendBatch: dropped a click (unsent ups)")
        | _ ->
            // A click (or a down and up pair) is sent even if Pause has been turned on (or
            // the state initialized) since it was queued: it cannot leave the button pressed,
            // and the user clicked before
            if sendOne msgs.[0] then
                // The down was sent: the rest (the up) must be sent, or the button stays pressed
                Thread.Sleep(BATCH_INPUT_INTERVAL_MS)
                addUnsent (sendInOrder true msgs.[1..])
)

// Called at exit before the hooks are removed: stops sending but the ups (see closing). A down
// resent after the hooks are removed would not be released by W10Wheel if its physical up has
// come already (and suppressed).
let beginClose () =
    Volatile.Write(closing, true)

// Set by the sender thread when it has handled the mark of closeInput (closeOnSender)
let private closeDone = new ManualResetEventSlim(false)

// Called at exit after the hooks are removed: queues a mark (no inputs) and waits for the sender
// thread to take it. Everything queued before it has been handled then, also the batch the
// sender had taken already (taken just before closeInput, draining the queue here would not see
// it, and the process could end before it is sent: the button would stay pressed). The ups
// queued (for downs resent earlier) are sent after the unsent ones, tried once with retries. The
// other inputs are dropped.
let closeInput () =
    Volatile.Write(closing, true)
    inputQueue.Add((0, null))
    if not (closeDone.Wait(1000)) then
        Debug.WriteLine("closeInput: timeout")

// The mark of closeInput, on the sender thread: the ups of the batches before it (unsent, see
// sendBatch) are sent, and closeInput is told
let private closeOnSender () =
    try
        lock sendLock (fun () -> retryUnsent true)
    finally
        closeDone.Set()

// While ups are unsent, they are tried again at this interval even if nothing is queued
// (e.g. SendInput fails while the secure desktop is shown)
let private UNSENT_RETRY_INTERVAL_MS = 100

let private retryUnsentIdle () = lock sendLock (fun () ->
    if not (Volatile.Read(&closing.contents)) then
        retryUnsent false
)

let private sendNext () =
    // Read without sendLock: unsent is written on this thread only (also at exit, see
    // closeOnSender), closing by beginClose and closeInput
    let retry =
        not (Volatile.Read(&closing.contents)) && not (isNull (Volatile.Read(&unsent.contents)))
    let timeout = if retry then UNSENT_RETRY_INTERVAL_MS else Timeout.Infinite
    let mutable item = Unchecked.defaultof<int * WinAPI.MINPUT[]>

    if inputQueue.TryTake(&item, timeout) then
        match item with
        | _, null -> closeOnSender ()
        | generation, msgs -> sendBatch generation msgs
    else
        retryUnsentIdle ()
    //let res = WinAPI.SendInput(uint32 msgs.Length, msgs, MINPUT_SIZE)
    //Debug.WriteLine(sprintf "sendinput: %d" res)

// An exception (none is expected) would end W10Wheel: the next inputs are sent
let private senderThread = new Thread(fun () ->
    while true do
        try
            sendNext ()
        with e ->
            Debug.WriteLine("sender: " + e.ToString())
)

//let private senderThread = new Thread(sender)
senderThread.IsBackground <- true
senderThread.Start()

let private taggedExtra (tag: uint32) (kind: ResendKind) (srcButton: int) (pressId: int): uint64 =
    if IntPtr.Size = 8 then
        let upper = (kindBits kind <<< 24) ||| ((uint64 (srcButton &&& 0xF)) <<< 20) ||| uint64 (pressId &&& PRESS_ID_MASK)
        (upper <<< 32) ||| uint64 tag
    else
        uint64 tag

let private resendExtra (kind: ResendKind) (srcButton: int) (pressId: int): uint64 =
    taggedExtra resendTag kind srcButton pressId

let private remapExtra (kind: ResendKind) (srcButton: int) (pressId: int): uint64 =
    taggedExtra remapTag kind srcButton pressId

#if E2E
// The E2E test build only (E2E/Run-E2E.ps1), never a release: the inputs of the test agent, injected
// with this marker in dwExtraInfo, are taken as physical (injected input is ignored). A release
// must not have it: running as administrator, W10Wheel
// would then resend the input of any program of a lower integrity, which Windows keeps from the
// windows of administrator. Its top bit is set: no tag of a resend has it (createRandomNumber).
let private E2E_MARKER = 0x80E2E000UL
let isE2EInput (extra: unativeint) = extra.ToUInt64() = E2E_MARKER
#endif

// LLMHF_INJECTED, LLMHF_LOWER_IL_INJECTED
// https://msdn.microsoft.com/en-ca/library/windows/desktop/ms644970(v=vs.85).aspx
// Events injected from a lower integrity level process have both bits set (flags = 3),
// so test the bits instead of comparing the whole value.
let private isInjected (info: HookInfo) =
#if E2E
    (info.flags &&& 0x3u) <> 0u && not (isE2EInput info.dwExtraInfo)
#else
    (info.flags &&& 0x3u) <> 0u
#endif

let isInjectedEvent (me: MouseEvent) =
    isInjected me.Info

// dwExtraInfo is pointer-sized: compare as 64-bit (ToUInt32() throws on 64-bit values)
let private isResendInfo (info: HookInfo) =
    (info.dwExtraInfo.ToUInt64() &&& 0xFFFFFFFFUL) = uint64 resendTag

let isResendEvent (me: MouseEvent) =
    isResendInfo me.Info

let isResendClickEvent (me: MouseEvent) =
    me.Info.dwExtraInfo.ToUInt64() = uint64 resendClickTag

let private isRemapInfo (info: HookInfo) =
    (info.dwExtraInfo.ToUInt64() &&& 0xFFFFFFFFUL) = uint64 remapTag

let isRemapEvent (me: MouseEvent) =
    isRemapInfo me.Info

// (kind, source physical button, press ID) of a resent or remapped input
let private resendKind (info: HookInfo): (ResendKind * int * int) option =
    if isInjected info && (isResendInfo info || isRemapInfo info) then
        decodeKind (info.dwExtraInfo.ToUInt64())
    else
        None

let private NO_PRESS = 0 // the IDs are 1 to PRESS_ID_MASK - 1

// The latest physical press of a button and the downs resent or remapped for it, as the hook sees
// them: in the order the target application gets the inputs, whenever SendInput returns. What
// reached the application, not what the triggers do with the up (Ctx.LastFlags).
type private Press =
    { // The ID of the last physical down (see handlingButton); the waits and resends for it carry
      // it (pressOf)
      mutable id: int
      // The device that pressed it (Devices), 0 if not known: its mapping is that of the press, also when
      // its down or its click is resent later
      mutable device: nativeint
      // The physical up of that press has passed W10Wheel (e.g. while paused, or after initState
      // reset the flags)
      mutable upPassed: bool
      // The press whose down (physical, resent alone, or remapped) has reached the application, with
      // no up since (NO_PRESS if none)
      mutable downPassedId: int
      // The output button (0..4, or -1 if none) of the down that reached the application
      mutable downPassedButton: int
      // The physical down of that press did not pass (W10Wheel suppressed it)
      mutable downSuppressed: bool
      // The presses whose up has been queued (see resendUp / sendRemapUp / releaseRemappedDowns)
      // for their down resent or remapped, as (pressId, isRemapped): their down is not dropped
      // if a later press has started before it is sent, it is released by that up.
      releasesQueued: List<int * bool>
      // Active (pressId, targetButton) pairs for remapped/resent downs (button <> srcButton) that
      // have passed the hook and whose Release has not yet passed the hook.
      remappedDownsPassed: List<int * int> }

let private isReleaseQueued (p: Press) (id: int) =
    p.releasesQueued.Exists(fun (qid, _) -> qid = id)

let private queueRelease (p: Press) (id: int) (isRemapped: bool) =
    p.releasesQueued.RemoveAll(fun (qid, _) -> qid = id) |> ignore
    p.releasesQueued.Add((id, isRemapped))
    while p.releasesQueued.Count > MAX_RELEASES_QUEUED do
        p.releasesQueued.RemoveAt(0)

// By button (0: left, 1: right, 2: middle, 3: X1, 4: X2).
// Used on the hook thread only (the exit included, see Program.procExit): with no lock.
let private presses =
    Array.init Remap.BUTTON_COUNT (fun _ ->
        { id = NO_PRESS; device = IntPtr.Zero; upPassed = false; downPassedId = NO_PRESS; downPassedButton = -1; downSuppressed = false
          releasesQueued = List<int * bool>(); remappedDownsPassed = List<int * int>() })
let mutable private lastPressId = 0

// Packed (pressId <<< 4) ||| targetButton currently held down by direct remapping (-1 if none),
// indexed by physical button.
let private remappedDirect = Array.create Remap.BUTTON_COUNT -1

let private packDirect (pressId: int) (targetBtn: int): int =
    (pressId <<< 4) ||| (targetBtn &&& 0xF)

let private unpackDirect (packed: int): (int * int) option =
    if packed < 0 then None else Some(packed >>> 4, packed &&& 0xF)

// The remap target resolved when resendDown ran, per physical button (those of the double
// trigger's pair are resent), so resendUp and releaseRemappedDowns release the exact same target
// even if remap config changes while held.
let private resentTargets = Array.init Remap.BUTTON_COUNT (fun _ -> ref (NO_PRESS, Remap.Target.NoChange))

let private clearResentTargetIf (srcButton: int) (expectedId: int) =
    if srcButton >= 0 && srcButton < resentTargets.Length then
        let cur = Volatile.Read(&resentTargets.[srcButton].contents)
        if fst cur = expectedId then
            Interlocked.CompareExchange(&resentTargets.[srcButton].contents, (NO_PRESS, Remap.Target.NoChange), cur) |> ignore

// A down resent as another button released before its up (releaseRemappedDowns, handlingButton): its
// up, when it comes, sends nothing (resendUp), as for Disabled: the button it was sent as has been
// released already
let private markResentReleased (srcButton: int) (id: int) =
    if srcButton >= 0 && srcButton < resentTargets.Length then
        let cur = Volatile.Read(&resentTargets.[srcButton].contents)
        if fst cur = id then
            Interlocked.CompareExchange(&resentTargets.[srcButton].contents, (id, Remap.Target.Disabled), cur) |> ignore

open WinAPI.Event

let private createInput (pt:WinAPI.POINT) (data:int) (flags:int) (time:uint32) (extra:uint64): WinAPI.MINPUT =
    let mi = WinAPI.MOUSEINPUT(pt.x, pt.y, (uint32 data), uint32 flags, time, UIntPtr(extra))
    WinAPI.MINPUT(mi)

// generation: the Pause generation to check an input against (see sendUnlessPaused)
let private enqueue (generation: int) (msgs: WinAPI.MINPUT[]) =
    inputQueue.Add((generation, msgs))

let private createButtonInput (pt: WinAPI.POINT) (button: int) (isDown: bool) (extra: uint64): WinAPI.MINPUT =
    let data, flags =
        match button with
        | 0 -> 0, (if isDown then MOUSEEVENTF_LEFTDOWN else MOUSEEVENTF_LEFTUP)
        | 1 -> 0, (if isDown then MOUSEEVENTF_RIGHTDOWN else MOUSEEVENTF_RIGHTUP)
        | 2 -> 0, (if isDown then MOUSEEVENTF_MIDDLEDOWN else MOUSEEVENTF_MIDDLEUP)
        | 3 -> WinAPI.XBUTTON1, (if isDown then MOUSEEVENTF_XDOWN else MOUSEEVENTF_XUP)
        | 4 -> WinAPI.XBUTTON2, (if isDown then MOUSEEVENTF_XDOWN else MOUSEEVENTF_XUP)
        | _ -> raise (ArgumentOutOfRangeException("button"))
    createInput pt data flags 0u extra

let private sendRemapDown (srcButton: int) (pressId: int) (targetButton: int) (pt: WinAPI.POINT) =
    enqueue (Ctx.getPauseGeneration()) [| createButtonInput pt targetButton true (remapExtra ResendKind.Down srcButton pressId) |]

let private sendRemapUp (srcButton: int) (pressId: int) (targetButton: int) (pt: WinAPI.POINT) =
    enqueue (Ctx.getPauseGeneration()) [| createButtonInput pt targetButton false (remapExtra ResendKind.Release srcButton pressId) |]

// The up of a down resent by the double trigger (resendDown), as the button it was sent as
let private sendResentUp (srcButton: int) (pressId: int) (targetButton: int) (pt: WinAPI.POINT) =
    enqueue (Ctx.getPauseGeneration()) [| createButtonInput pt targetButton false (resendExtra ResendKind.Release srcButton pressId) |]

// Called by the mouse hook for a button down or up before it is handled, also while Pause is
// being turned on (Dispatcher): true to drop it.
// - A down resent/remapped for a press whose physical up has passed (or for an earlier press)
//   would leave the button pressed. Not if its up has been queued (releasesQueued): it comes
//   after, and the press would be lost.
// - The up queued for a down that did not reach the application (dropped above,
//   or not sent) would be an up without a down (e.g. a right up opens a context menu).
// The up queued ends its press's wait for its down (releasesQueued), dropped or passed.
let dropResent (button: int) (isDown: bool) (info: HookInfo): bool =
    match resendKind info with
    | Some(ResendKind.Down, srcButton, id) when isDown ->
        let p = presses.[srcButton]
        if (id <> p.id || p.upPassed) && not (isReleaseQueued p id) then
            Debug.WriteLine("dropResent: a down after its physical up")
            // Its target forgotten: it did not reach the application, nothing is released for it
            // (releaseRemappedDowns, e.g. at exit with the hooks removed: the up would pass alone)
            clearResentTargetIf srcButton id
            true
        else
            false
    | Some(ResendKind.Release, srcButton, id) when not isDown ->
        let p = presses.[srcButton]
        let allow =
            p.releasesQueued.RemoveAll(fun (qid, _) -> qid = id) |> ignore
            id = p.downPassedId || p.remappedDownsPassed.Exists(fun (pid, _) -> pid = id)
        if not allow then
            Debug.WriteLine("dropResent: an up for a down not passed")
            true
        else
            false
    | _ ->
        false

// Called by the mouse hook before handling a button down or up that is not dropped:
// a physical down starts a new press.
// A button still held by direct remapping has had its up missed (e.g. Windows skipped the hook):
// the button sent for it is released now, before the triggers, which may take this down
// (applyDirectRemap would not see it, e.g. the scroll trigger pressed out of an excluded program).
// So is a down resent as another button that has passed the hook (the double trigger's,
// remappedDownsPassed) with no up queued for it: its up was missed too, the other button would stay
// pressed. One not passed yet is dropped when it comes (dropResent: not of this press).
let handlingButton (button: int) (isDown: bool) (info: HookInfo) (device: nativeint) =
    if isDown && not (isInjected info) then
        let p = presses.[button]
        match unpackDirect (Interlocked.Exchange(&remappedDirect.[button], -1)) with
        | Some(oldId, oldTarget) ->
            Debug.WriteLine("handlingButton: a remapped down whose up was missed")
            queueRelease p oldId true
            sendRemapUp button oldId oldTarget info.pt
        | None -> ()
        for (oldId, target) in p.remappedDownsPassed do
            if not (isReleaseQueued p oldId) then
                Debug.WriteLine("handlingButton: a down resent as another button whose up was missed")
                queueRelease p oldId true
                markResentReleased button oldId
                sendResentUp button oldId target info.pt
        lastPressId <- lastPressId % (PRESS_ID_MASK - 1) + 1
        p.id <- lastPressId
        p.device <- device
        p.upPassed <- false
        p.downSuppressed <- false

// Called by the mouse hook after handling a button down or up (passed: passed on)
let handledButton (button: int) (isDown: bool) (info: HookInfo) (passed: bool) =
    let p = presses.[button]
    if isDown && not passed && not (isInjected info) then
        p.downSuppressed <- true

    if passed then
        if isDown then
            match resendKind info with
            | Some(ResendKind.Down, srcButton, id) ->
                let srcPress = presses.[srcButton]
                srcPress.downPassedId <- id
                srcPress.downPassedButton <- button
                if button <> srcButton then
                    srcPress.remappedDownsPassed.RemoveAll(fun (pid, _) -> pid = id) |> ignore
                    srcPress.remappedDownsPassed.Add((id, button))
                    while srcPress.remappedDownsPassed.Count > MAX_RELEASES_QUEUED do
                        srcPress.remappedDownsPassed.RemoveAt(0)
            | _ when not (isInjected info) ->
                p.downPassedId <- p.id
                p.downPassedButton <- button
                p.releasesQueued.RemoveAll(fun (_, isRemapped) -> not isRemapped) |> ignore
            | _ -> ()
        else
            match resendKind info with
            | Some(ResendKind.Release, srcButton, id) ->
                let srcPress = presses.[srcButton]
                srcPress.remappedDownsPassed.RemoveAll(fun (pid, _) -> pid = id) |> ignore
                if srcPress.downPassedId = id then
                    srcPress.downPassedId <- NO_PRESS
                    srcPress.downPassedButton <- -1
            | _ when not (isInjected info) ->
                if p.downPassedButton = button || p.downPassedButton < 0 then
                    p.downPassedId <- NO_PRESS
                    p.downPassedButton <- -1
                p.upPassed <- true
            | _ -> ()

    // The physical up of the press is handled (suppressed or passed): the press is over. A later
    // up whose down the hook did not see (e.g. pressed on another desktop) is not taken for an
    // up without its down (dropLoneUp).
    if not isDown && not (isInjected info) then
        p.downSuppressed <- false

// Whether the physical up of the button's press has no down in the application to release: its
// physical down was suppressed, and no down was resent for it, or one sent as another button whose
// up is queued already (e.g. a remapped down sent late, after the mapping was turned off: the up
// queued releases it, the physical up would pass alone). A down sent as another button whose up is
// not queued is still held: the physical up releases it (applyDirectRemap), also after ending the
// double trigger's wait of the other button.
let private hasNoDownPassed (button: int) (info: HookInfo): bool =
    let p = presses.[button]
    let downPassed =
        p.downPassedId = p.id && (p.downPassedButton = button || not (isReleaseQueued p p.id))
    not (isInjected info) && p.downSuppressed && not downPassed

// Called by the mouse hook when a button up is about to be passed on (by the handlers,
// or while Pause is being turned on): true to suppress it instead. If the physical down of its press was
// suppressed and no down resent for it is left for the up to release (hasNoDownPassed), the
// application has the button released (or got a whole click instead): the up alone would be an up
// without a down (e.g. a right up opens a context menu). The press is ended then: a down resent
// late for it is dropped (dropResent).
let dropLoneUp (button: int) (info: HookInfo): bool =
    if Volatile.Read(&remappedDirect.[button]) >= 0 then
        false
    else
        let p = presses.[button]
        if hasNoDownPassed button info then
            Debug.WriteLine("dropLoneUp: an up whose down did not reach the application")
            p.upPassed <- true
            true
        else
            false

// dropLoneUp for an up of the double trigger's pair (on the hook thread); false for another event
let dropLoneUpOf (up: MouseEvent): bool =
    up.IsUp && dropLoneUp (Mouse.buttonOf up) up.Info

// Whether an up would be dropped as an up without its down (as dropLoneUp tells, without ending its
// press): before it is offered to the double trigger's wait (on the hook thread)
let isLoneUp (up: MouseEvent): bool =
    if not up.IsUp then raise (ArgumentException())
    let button = Mouse.buttonOf up
    Volatile.Read(&remappedDirect.[button]) < 0 && hasNoDownPassed button up.Info

// For the physical up of a press whose down was resent alone (on the hook thread): whether that down
// has reached the application as the button itself. The up passes as it is then (the target of the
// resent down is forgotten: it is released). Not resent (resendUp): the button pressed again before
// the sender has sent the up, its down passed (e.g. over an excluded window), would drop that up as
// of an earlier press (dropResent): down, down, up. Nor would the up come while SendInput fails. Not
// one sent as another button (the negation of hasNoDownPassed holds for it too).
let takeResentDownPassed (up: MouseEvent): bool =
    if not up.IsUp then raise (ArgumentException())
    let button = Mouse.buttonOf up
    let p = presses.[button]
    let passed = p.downPassedId = p.id && p.downPassedButton = button
    if passed then
        clearResentTargetIf button p.id
    passed

// A press: its ID, and the device that made it
[<Struct>]
type PressRef = { id: int; device: nativeint }

// The current press of the button of an event (on the hook thread)
let pressOf (me: MouseEvent): PressRef =
    let p = presses.[Mouse.buttonOf me]
    { id = p.id; device = p.device }

// Releases the target buttons that buttons (their physical ones) still hold as remapped (direct remap,
// a down resent by the double trigger that passed the hook, or one still queued). asItself: also a
// down resent as the button itself, released by the physical up otherwise.
let private releaseDowns (buttons: int list) (asItself: bool) =
    let pt = Host.getCursorPos () |> Option.defaultValue (WinAPI.POINT(0, 0))
    let toRelease = List<int * int * int * bool>()

    for i in buttons do
        match unpackDirect (Interlocked.Exchange(&remappedDirect.[i], -1)) with
        | Some(id, targetBtn) ->
            queueRelease presses.[i] id true
            toRelease.Add((i, id, targetBtn, true))
        | None -> ()

    for i in buttons do
        let p = presses.[i]
        for (id, targetBtn) in p.remappedDownsPassed do
            if not (isReleaseQueued p id) then
                queueRelease p id true
                toRelease.Add((i, id, targetBtn, false))

    // Only those resent as another button: the others keep their target for their up (resendUp: e.g.
    // Disabled sends nothing), which would be taken for the button itself without it
    for i in buttons do
        match Volatile.Read(&resentTargets.[i].contents) with
        // Of the press now: that of an earlier one may be left (e.g. its up passed after the state was
        // initialized), whose button is released already
        | id, Remap.Target.NoChange when asItself && id <> NO_PRESS && id = presses.[i].id ->
            markResentReleased i id
            if not (isReleaseQueued presses.[i] id) then
                queueRelease presses.[i] id false
                toRelease.Add((i, id, i, false))
        | recordedId, Remap.Target.Button dst when recordedId <> NO_PRESS && dst <> i ->
            markResentReleased i recordedId
            let added =
                let p = presses.[i]
                if isReleaseQueued p recordedId then
                    false
                else
                    queueRelease p recordedId true
                    true
            if added then
                toRelease.Add((i, recordedId, dst, false))
        | _ -> ()

    let gen = Ctx.getPauseGeneration()
    for (srcBtn, id, targetBtn, isRemapTag) in toRelease do
        if isRemapTag then
            sendRemapUp srcBtn id targetBtn pt
        else
            enqueue gen [| createButtonInput pt targetBtn false (resendExtra ResendKind.Release srcBtn id) |]

let releaseRemappedDowns () =
    InputThread.assertInputThread "Windows.releaseRemappedDowns"
    releaseDowns [ 0 .. Remap.BUTTON_COUNT - 1 ] false

// The device that pressed a button has been removed: what W10Wheel sent for it is released, the up does
// not come
let releaseButton (button: int) =
    InputThread.assertInputThread "Windows.releaseButton"
    releaseDowns [ button ] true

// The buttons' ups may have been missed (no hook saw them; the physical up reached the application
// then): the session was locked or the system suspended (Ctx.inputLost), or Windows had removed the
// mouse hook. The suppressed downs are forgotten, so that the up of a press made meanwhile (which
// reached the application too) is not taken for an up without its down (dropLoneUp). A down resent
// alone still queued for a press whose up has not been resent (releasesQueued) is dropped when it
// comes (as after a passed up, dropResent), or it would reach the application alone and the button
// stay pressed (e.g. the double trigger's wait timed out, then the up missed); one whose up is
// queued passes with it (the click is whole). The press IDs are kept (resent events in flight are
// still told). On the input thread, as the hooks.
let forgetPresses () =
    InputThread.assertInputThread "Windows.forgetPresses"
    releaseRemappedDowns ()
    for i in 0 .. Remap.BUTTON_COUNT - 1 do
        let p = presses.[i]
        p.downSuppressed <- false
        if p.downPassedButton = i then
            p.downPassedButton <- -1
        if not (isReleaseQueued p p.id) then
            p.upPassed <- true

// The mapping applied, or turned on or off by a trigger change (Remap.resetHeld), or the state
// initialized (Esc, --sendInitState: Ctx.initState): the presses held as remapped are not
// continued. Their targets are released now, and the physical up of their button, which comes
// later, is dropped as an up whose down did not reach the application (dropLoneUp; the double
// trigger's up resent for it sends nothing, its down's release sent first: markResentReleased).
// Nothing is held as remapped after it, so an inactive mapping passes the buttons as before remapping
// existed (Dispatcher.procMouse). On the input thread, as the hook.
let resetRemapState () =
    InputThread.assertInputThread "Windows.resetRemapState"
    let held =
        Array.init Remap.BUTTON_COUNT (fun i ->
            let p = presses.[i]
            Volatile.Read(&remappedDirect.[i]) >= 0
            || (p.id <> NO_PRESS && p.downPassedId = p.id && p.downPassedButton >= 0 && p.downPassedButton <> i)
            // The double trigger's down resent as another button only (as releaseRemappedDowns):
            // one resent as it is (not remapped) is kept, its up passes later
            || (p.id <> NO_PRESS
                && (match Volatile.Read(&resentTargets.[i].contents) with
                    | id, Remap.Target.Button dst -> id = p.id && dst <> i
                    | _ -> false)))
    releaseRemappedDowns ()
    for i in 0 .. Remap.BUTTON_COUNT - 1 do
        if held.[i] then
            let p = presses.[i]
            p.downSuppressed <- true
            p.downPassedId <- NO_PRESS
            p.downPassedButton <- -1

let setResetRemapState () =
    Remap.setResetHeld resetRemapState
    Ctx.setResetRemapState resetRemapState

// Applies simple remapping after scroll processing for a button event that would pass to the app.
let applyDirectRemap (button: int) (isDown: bool) (info: HookInfo) (passOriginal: unit -> nativeint): nativeint =
    if isInjected info then
        passOriginal ()
    elif not isDown then
        match unpackDirect (Interlocked.Exchange(&remappedDirect.[button], -1)) with
        | Some(id, targetBtn) ->
            queueRelease presses.[button] id true
            sendRemapUp button id targetBtn info.pt
            IntPtr(1)
        | None ->
            let p = presses.[button]
            if p.downPassedId = p.id && p.downPassedButton >= 0 && p.downPassedButton <> button && not (isReleaseQueued p p.downPassedId) then
                let id = p.downPassedId
                let targetBtn = p.downPassedButton
                queueRelease p id true
                clearResentTargetIf button id
                p.upPassed <- true
                enqueue (Ctx.getPauseGeneration()) [| createButtonInput info.pt targetBtn false (resendExtra ResendKind.Release button id) |]
                IntPtr(1)
            elif dropLoneUp button info then
                IntPtr(1)
            else
                passOriginal ()
    else
        // (A remapped down whose up was missed has been released by handlingButton)
        if Ctx.isPaused () || not (Remap.isActive ()) then
            passOriginal ()
        else
            match Devices.getTarget presses.[button].device button with
            | Remap.Target.NoChange -> passOriginal ()
            | Remap.Target.Disabled -> IntPtr(1)
            | Remap.Target.Button targetBtn ->
                let id = presses.[button].id
                Volatile.Write(&remappedDirect.[button], packDirect id targetBtn)
                sendRemapDown button id targetBtn info.pt
                IntPtr(1)

// Whether VH Adjuster is used in the scroll in progress (initScroll): the program scrolled may have
// its own Horizontal Scroll
let mutable private vhAdjusting = false
let isVhAdjusting () = vhAdjusting

// It has scrolled: the press of the drag trigger is a drag (see EventHandler.dragStart). Its cursor is
// changed now if the cursor has not moved (e.g. a drag toward the edge of the screen it is at).
let private setScrolled () =
    if not (Ctx.isScrolled()) then
        Ctx.setScrolled()
        if Ctx.isDragTrigger() && not (Ctx.isKeyboardScrollMode())
           && Ctx.isCursorChange() && not vhAdjusting then
            WinCursor.changeVOnce()

// The wheel events of scroll mode
let sendInput (pt:WinAPI.POINT) (data:int) (flags:int) (time:uint32) (extra:uint32) =
    let input = createInput pt data flags time (uint64 extra)
    setScrolled ()
    //WinAPI.SendInput(1u, [|input|], MINPUT_SIZE)
    enqueue (Ctx.getPauseGeneration()) [|input|]

// H-Scroll Compatibility: the horizontal scroll of a program that ignores WM_MOUSEHWHEEL (e.g. the
// file list of Explorer), in its list (Ctx.hScrollPrograms), is sent to a scroll bar as WM_HSCROLL,
// posted to the window that has it (hWnd): its own (bar 0), or a ScrollBar control (bar, its
// parent getting it). Found when scroll mode starts (initHScroll), None to send WM_MOUSEHWHEEL.
type private HScrollTarget = { hWnd: nativeint; bar: nativeint }

let mutable private hScrollTarget: HScrollTarget option = None
// The characters (lines) scrolled by a notch (WHEEL_DELTA), as set in Windows, and the delta times
// them not scrolled yet (less than a line): as a window scrolls for WM_MOUSEHWHEEL. A page a notch
// instead (hScrollPage) if Windows is set so (WHEEL_PAGESCROLL), and no more than 100 characters
// (more: many messages posted by a move, on the input thread)
let private HSCROLL_CHARS_MAX = 100u
let mutable private hScrollChars = 3
let mutable private hScrollPage = false
// In Int64: a large delta (e.g. of a large multiplier of the custom table) times the characters is
// more than an Int32 (its sign would turn)
let mutable private hScrollRest = 0L
// The lines (pages) posted for a delta (a move: Real Wheel Mode sends its notches as one): no more
// than 100, the others dropped (a large delta would post thousands, filling the queue of the
// window, SB_ENDSCROLL not posted, on the input thread)
let private HSCROLL_LINES_MAX = 100L

// Deltas of the horizontal wheel as WM_MOUSEHWHEEL, each an input (as Real Wheel Mode sends a notch:
// the delta of a message is 16 bits)
let private sendHWheels (pt: WinAPI.POINT) (delta: int) (count: int) =
    for _ in 1 .. count do
        sendInput pt delta MOUSEEVENTF_HWHEEL 0u 0u

// The deltas of the horizontal wheel (count of delta, as WM_MOUSEHWHEEL: positive to the right; more
// than one: the notches of a move in Real Wheel Mode) sent as the lines they make together, each
// SB_LINERIGHT or SB_LINELEFT (pages: SB_PAGERIGHT, SB_PAGELEFT), no more than HSCROLL_LINES_MAX,
// then SB_ENDSCROLL.
// The rest of the other direction is dropped. If a message cannot be posted (e.g. to a program of
// an administrator, or its queue full), the rest of the scroll is sent as WM_MOUSEHWHEEL, and so are
// the deltas (each an input) none of whose lines was posted. Not a delta some of whose were: the
// window would scroll twice (if it takes WM_MOUSEHWHEEL too), its lines not posted are dropped.
let private sendHScroll (pt: WinAPI.POINT) (target: HScrollTarget) (delta: int) (count: int) =
    setScrolled ()
    if (hScrollRest > 0L && delta < 0) || (hScrollRest < 0L && delta > 0) then
        hScrollRest <- 0L
    let restBefore = abs hScrollRest
    hScrollRest <- hScrollRest + int64 delta * int64 count * int64 hScrollChars
    let lines = hScrollRest / int64 WinAPI.WHEEL_DELTA
    hScrollRest <- hScrollRest - lines * int64 WinAPI.WHEEL_DELTA
    let lines = max -HSCROLL_LINES_MAX (min HSCROLL_LINES_MAX lines)
    if lines <> 0L then
        let post code = Host.postMessage target.hWnd WinAPI.WM_HSCROLL code target.bar
        let code =
            match lines > 0L, hScrollPage with
            | true, false -> WinAPI.SB_LINERIGHT
            | false, false -> WinAPI.SB_LINELEFT
            | true, true -> WinAPI.SB_PAGERIGHT
            | false, true -> WinAPI.SB_PAGELEFT
        let mutable posted = 0L
        while posted < abs lines && post code do
            posted <- posted + 1L
        if posted < abs lines || not (post WinAPI.SB_ENDSCROLL) then
            hScrollTarget <- None
            if posted < abs lines then
                // The deltas some of whose lines were posted (each making its lines, in 120ths of a
                // line, after the rest before them), none if none was; the others as WM_MOUSEHWHEEL
                let ofDelta = abs (int64 delta) * int64 hScrollChars
                let started =
                    if posted = 0L then 0L
                    else (posted * int64 WinAPI.WHEEL_DELTA - restBefore + ofDelta - 1L) / ofDelta
                let left = int64 count - started
                Debug.WriteLine(sprintf "sendHScroll: %d of %d lines posted, %d of %d deltas as WM_MOUSEHWHEEL"
                                    posted (abs lines) left count)
                if left > 0L then
                    sendHWheels pt delta (int left)

// A ScrollBar control destroyed (e.g. made again) or moved to another window: its parent still
// gets the messages (posted), and does nothing with them
let private isBarGone (target: HScrollTarget) =
    target.bar <> IntPtr.Zero && Host.parentWindow target.bar <> target.hWnd

// Deltas of the horizontal wheel (count of delta): to the scroll bar of H-Scroll Compatibility if
// there is one (as WM_MOUSEHWHEEL from then on if it is gone)
let private sendHWheelInputs (pt: WinAPI.POINT) (delta: int) (count: int) =
    match hScrollTarget with
    | Some(target) when isBarGone target ->
        Debug.WriteLine("sendHWheelInput: the scroll bar is gone, WM_MOUSEHWHEEL sent")
        hScrollTarget <- None
        sendHWheels pt delta count
    | Some(target) -> sendHScroll pt target delta count
    | None -> sendHWheels pt delta count

let private sendHWheelInput (pt: WinAPI.POINT) (delta: int) = sendHWheelInputs pt delta 1

let private passInt (d: int) = d

let mutable private addAccelIf = passInt

let private reverseIfFlip (d: int) = -d
let mutable private reverseIfV = passInt
let mutable private reverseIfH = reverseIfFlip

let private swapIfOn (x: int) (y: int) = (y, x)
let private swapIfOff (x: int) (y: int) = (x, y)
let mutable private swapIf = swapIfOff

// d == Not Zero
let private getNearestIndex (d:int) (thr:int[]): int =
    let ad = Math.Abs(d)

    let rec loop i =
        match thr.[i] with
        | n when n = ad -> i
        | n when n > ad ->
            // i = 0: smaller than the first threshold (custom tables may not start with 1)
            if i = 0 then i
            elif n - ad < Math.Abs(thr.[i - 1] - ad) then i else i - 1
        | _ ->
            if i <> thr.Length - 1 then loop (i + 1) else i

    loop 0

let mutable private accelThreshold: int[] = null
let mutable private accelMultiplier: double[] = null

let private addAccel (d:int) =
    let i = getNearestIndex d (accelThreshold)
    int ((double d) * accelMultiplier.[i])

let mutable private vwCount = 0
let mutable private hwCount = 0

type MoveDirection =
    | Plus
    | Minus
    | Zero

let mutable private vLastMove: MoveDirection = Zero
let mutable private hLastMove: MoveDirection = Zero

let mutable private vWheelMove = 0
let mutable private hWheelMove = 0
let mutable private quickTurn = false

let startWheelCount () =
    Debug.WriteLine("startWheelCount")
    vwCount <- if Ctx.isQuickFirst() then vWheelMove else vWheelMove / 2
    hwCount <- if Ctx.isQuickFirst() then hWheelMove else hWheelMove / 2
    vLastMove <- Zero
    hLastMove <- Zero

let mutable private wheelDelta = 0

// The delta of a notch, in the direction of the move
let private notchOf input = if input > 0 then wheelDelta else -wheelDelta

let private getVWheelDelta input = reverseIfV (notchOf input)
let private getHWheelDelta input = reverseIfH (notchOf input)

let private isTurnMove last d =
    match last with
    | Zero -> false
    | Plus -> d < 0
    | Minus -> d > 0

// The notches sent for a move: no more than this, the others dropped (a move no mouse gives would
// queue inputs without end)
let private NOTCHES_MAX = 256

// The notches of a count of moves (wheelMove each), and the count left
let private takeNotches (count: int) (wheelMove: int): int * int =
    if wheelMove > 0 then min (count / wheelMove) NOTCHES_MAX, count % wheelMove else 0, count

// On a turn, the move left from the other direction does not count: start counting again
// as at the scroll start (quickTurn sends a notch at once, like quickFirst).
// A move larger than wheelMove sends a notch for each wheelMove. The notch sound (an option) plays the
// clicks of the notches, of the vertical wheel only (fewer on a fast scroll: see NotchSound).
let private sendRealVWheel pt d =
    let send () = sendInput pt (getVWheelDelta d) MOUSEEVENTF_WHEEL 0u 0u

    if isTurnMove vLastMove d then
        vwCount <- if quickTurn then vWheelMove else vWheelMove / 2

    vwCount <- vwCount + Math.Abs(d)

    let notches, rest = takeNotches vwCount vWheelMove
    vwCount <- rest
    for _ in 1 .. notches do send()

    if notches > 0 && NotchSound.isEnabled() then
        Host.playNotches notches

    vLastMove <- if d > 0 then Plus else Minus

// The scroll speeds of the settings (percent), and what is left of the deltas of the moves by them
// (hundredths of a delta, less than 1, with its sign): added to the next move, or a slow scroll at a
// low speed would send nothing
let mutable private vSpeed = 100
let mutable private hSpeed = 100
let mutable private vSpeedRest = 0
let mutable private hSpeedRest = 0

// The largest delta a wheel message holds (16 bits, signed): a larger one could turn the other way
let private DELTA_MAX = 32767L

// The delta to send for a delta at a speed, and what is left. Of the delta as accelerated, a whole
// number already: at 100 the same is sent as without a speed, and a lower speed never sends more
// than a higher one (with the fraction the acceleration drops, 90 would send more than 100). More
// than DELTA_MAX is dropped, not left.
let private bySpeed (speed: int) (rest: int) (d: int): int * int =
    let total = int64 d * int64 speed + int64 rest
    let delta = total / 100L
    int (max -DELTA_MAX (min DELTA_MAX delta)), int (total - delta * 100L)

// Not a delta of 0 (e.g. a small move at a low speed, or with a multiplier smaller than 1): it would
// not scroll
let private sendDirectVWheel (pt:WinAPI.POINT) (d:int) =
    let speeded, rest = bySpeed vSpeed vSpeedRest (addAccelIf d)
    vSpeedRest <- rest
    let delta = reverseIfV speeded
    if delta <> 0 then
        sendInput pt delta MOUSEEVENTF_WHEEL 0u 0u
        Inertia.record Inertia.Vertical delta

// The notches of a move sent together: each an input of the horizontal wheel, to the scroll bar of
// H-Scroll Compatibility as one (its lines no more than HSCROLL_LINES_MAX a move, one SB_ENDSCROLL)
let private sendRealHWheel pt d =
    if isTurnMove hLastMove d then
        hwCount <- if quickTurn then hWheelMove else hWheelMove / 2

    hwCount <- hwCount + Math.Abs(d)

    let notches, rest = takeNotches hwCount hWheelMove
    hwCount <- rest
    if notches > 0 then
        sendHWheelInputs pt (getHWheelDelta d) notches

    hLastMove <- if d > 0 then Plus else Minus

let private sendDirectHWheel (pt:WinAPI.POINT) (d:int) =
    let speeded, rest = bySpeed hSpeed hSpeedRest (addAccelIf d)
    hSpeedRest <- rest
    let delta = reverseIfH speeded
    if delta <> 0 then
        sendHWheelInput pt delta
        Inertia.record Inertia.Horizontal delta

let mutable private sendVWheel = sendDirectVWheel
let mutable private sendHWheel = sendDirectHWheel

type VHDirection =
    | Vertical
    | Horizontal
    | NonDirection

//let mutable private vhDirection: VHDirection = NonDirection
let mutable private fixedVHD: VHDirection = NonDirection
let mutable private latestVHD: VHDirection = NonDirection

(*
let private setVHA vha =
    match vha with
    | Vertical ->
        vhDirection <- Vertical
        if Ctx.isCursorChange() then WinCursor.changeV()
    | Horizontal ->
        vhDirection <- Horizontal
        if Ctx.isCursorChange() then WinCursor.changeH()
    | NonDirection -> ()
*)

let private changeCursorVHD vhd =
    match vhd with
    | Vertical ->
        if Ctx.isCursorChange() then WinCursor.changeV()
    | Horizontal ->
        if Ctx.isCursorChange() then WinCursor.changeH()
    | NonDirection -> ()

(*
let private setVerticalVHA () =
    vhDirection <- Vertical
    if Ctx.isCursorChange() then WinCursor.changeV()

let private setHorizontalVHA () =
    vhDirection <- Horizontal
    if Ctx.isCursorChange() then WinCursor.changeH()
*)

let private getFirstVHD (adx: int) (ady: int): VHDirection =
    let mthr = Ctx.getFirstMinThreshold()
    if adx > mthr || ady > mthr then
        let y = if Ctx.isFirstPreferVertical() then ady * 2 else ady
        if y >= adx then Vertical else Horizontal
    else
        NonDirection

let mutable private switchingThreshold = 0

let private switchVHD adx ady =
    let sthr = switchingThreshold
    if ady > sthr then
        Vertical
    elif adx > sthr then
        Horizontal
    else
        NonDirection

let private switchVHDifNone adx ady = fixedVHD
let mutable private switchVHDif = switchVHD

let private sendWheelVHA (wspt:WinAPI.POINT) (dx:int) (dy:int) =
    let adx = Math.Abs(dx)
    let ady = Math.Abs(dy)

    let curVHD =
        match fixedVHD with
        | NonDirection ->
            fixedVHD <- getFirstVHD adx ady
            fixedVHD
        | _ -> switchVHDif adx ady

    if curVHD <> NonDirection && curVHD <> latestVHD then
        changeCursorVHD curVHD
        latestVHD <- curVHD
        Inertia.switchTo (if curVHD = Vertical then Inertia.Vertical else Inertia.Horizontal)

    match latestVHD with
    | Vertical -> if dy <> 0 then sendVWheel wspt dy
    | Horizontal -> if dx <> 0 then sendHWheel wspt dx
    | _ -> ()

let mutable private verticalThreshold = 0
let mutable private horizontalThreshold = 0

let private sendWheelStdHorizontal (wspt:WinAPI.POINT) (dx:int) (dy:int) =
    if Math.Abs(dx) > horizontalThreshold then
        sendHWheel wspt dx

let private sendWheelStdNone (wspt:WinAPI.POINT) (dx:int) (dy:int) = ()

let mutable private sendWheelStdIfHorizontal = sendWheelStdHorizontal

let private sendWheelStd (wspt:WinAPI.POINT) (dx:int) (dy:int) =
    if Math.Abs(dy) > verticalThreshold then
        sendVWheel wspt dy

    sendWheelStdIfHorizontal wspt dx dy

let mutable private sendWheelIf = sendWheelStd

let mutable private scrollStartPoint: (int * int) = 0, 0

let sendWheel (movePt: WinAPI.POINT) =
    let sx, sy = scrollStartPoint
    let dx, dy = swapIf (movePt.x - sx) (movePt.y - sy)
    let wspt = WinAPI.POINT(sx, sy)
    sendWheelIf wspt dx dy

// A move is cut to this: its double and its sum with a count fit in an int (Math.Abs throws for the
// smallest int)
let private MOVE_MAX = Int32.MaxValue / 4

let private sendWheelRaw (time: uint32) (x: int) (y: int): unit =
    let sx, sy = scrollStartPoint
    // x and y are relative moves. WM_INPUT already queued is still handled after scroll mode
    // has ended (RawInput unregistered), also after another has started (the hooks come before the
    // queued messages): a move before its start is dropped, it would be taken for a drag and the
    // click lost. Dropped while the scroll of a drag trigger is held (its move within dragThreshold,
    // see EventHandler.dragStart).
    if Ctx.isScrollMode() && not (Ctx.isScrollHeld()) && not (Ctx.isBeforeScrollStart time)
       && (x <> 0 || y <> 0) then
        let cut (d: int) = max -MOVE_MAX (min MOVE_MAX d)
        let dx, dy = swapIf (cut x) (cut y)
        let wspt = WinAPI.POINT(sx, sy)
        Inertia.moved time dx dy
        sendWheelIf wspt dx dy
        Inertia.afterMove ()

let setSendWheelRaw (): unit =
    RawInput.setSendWheelRaw sendWheelRaw

let private buttonOfClick (mc: MouseClick): int =
    match mc with
    | LeftClick(_) -> 0
    | RightClick(_) -> 1
    | MiddleClick(_) -> 2
    | X1Click(_) -> 3
    | X2Click(_) -> 4

let private createClickFor (pt: WinAPI.POINT) (button: int) (extra: uint64): WinAPI.MINPUT[] =
    [| createButtonInput pt button true extra
       createButtonInput pt button false extra |]

// Send MiddleClick is never remapped.
let sendMiddleClick (info: HookInfo) =
    enqueue (Ctx.getPauseGeneration()) (createClickFor info.pt 2 (uint64 resendClickTag))

// By the mapping of the device as it is now, not as it was at the press: as for a press made now
let private targetOfResend (press: PressRef) (physButton: int): Remap.Target =
    if Ctx.isPaused () || not (Remap.isActive ()) then
        Remap.Target.NoChange
    else
        Devices.getTarget press.device physButton

let private resolveResendButton (press: PressRef) (physButton: int): int option =
    match targetOfResend press physButton with
    | Remap.Target.NoChange -> Some physButton
    | Remap.Target.Button dst -> Some dst
    | Remap.Target.Disabled -> None

// The resent downs and ups are checked by the hook (dropResent), the generation is checked for wheel
// events only (sendUnlessPaused)
let resendClick (press: PressRef) (mc: MouseClick) =
    match resolveResendButton press (buttonOfClick mc) with
    | Some dst -> enqueue (Ctx.getPauseGeneration()) (createClickFor mc.Info.pt dst (uint64 resendClickTag))
    | None -> ()

// press: that of the physical down (pressOf, recorded when the wait started)
let resendDown (press: PressRef) (me: MouseEvent) =
    let generation = Ctx.getPauseGeneration()
    if not me.IsDown then raise (ArgumentException())
    let srcButton = Mouse.buttonOf me
    let pressId = press.id
    let target = targetOfResend press srcButton
    Volatile.Write(resentTargets.[srcButton], (pressId, target))
    match target with
    | Remap.Target.Disabled -> ()
    | Remap.Target.NoChange ->
        enqueue generation [| createButtonInput me.Info.pt srcButton true (resendExtra ResendKind.Down srcButton pressId) |]
    | Remap.Target.Button dst ->
        enqueue generation [| createButtonInput me.Info.pt dst true (resendExtra ResendKind.Down srcButton pressId) |]

// The up of a down resent alone that has not reached the hook yet, or was sent as another button
// (not one passed as the button itself: takeResentDownPassed), for the physical up (suppressed) of
// the current press: called on the hook thread
let resendUp (me: MouseEvent) =
    if not me.IsUp then raise (ArgumentException())
    let srcButton = Mouse.buttonOf me
    let id = (pressOf me).id
    let recordedId, target = Volatile.Read(&resentTargets.[srcButton].contents)
    if recordedId = id then
        clearResentTargetIf srcButton id
    let dstOpt =
        if recordedId = id then
            match target with
            | Remap.Target.Disabled -> None
            | Remap.Target.NoChange -> Some srcButton
            | Remap.Target.Button dst -> Some dst
        else
            Some srcButton
    match dstOpt with
    | None -> ()
    | Some dst ->
        queueRelease presses.[srcButton] id (dst <> srcButton)
        enqueue (Ctx.getPauseGeneration()) [| createButtonInput me.Info.pt dst false (resendExtra ResendKind.Release srcButton id) |]

// Resends a down and an up (at different points). The same button's down and up are sent
// as one batch, like resendClick: 10 ms apart, the up with retries and waited for at exit.
let resendDownUp (press: PressRef) (down: MouseEvent) (up: MouseEvent) =
    let generation = Ctx.getPauseGeneration()
    // Not of different buttons: the other button's up passes as it is (EventHandler.
    // offerEventWaiter). SameButton is also true for an up and a down: both checked.
    if not (down.IsDown && up.IsUp && down.SameButton up) then raise (ArgumentException())
    let srcButton = Mouse.buttonOf down
    match resolveResendButton press srcButton with
    | Some dst ->
        let extra = resendExtra ResendKind.Plain srcButton NO_PRESS
        enqueue generation [| createButtonInput down.Info.pt dst true extra; createButtonInput up.Info.pt dst false extra |]
    | None -> ()

open WinAPI.VKey

let private checkAsyncKeyState (vKey:int) =
    (Host.getAsyncKeyState vKey &&& 0x8000s) <> 0s  // most significant bit: key is down

let checkShiftState () = checkAsyncKeyState(VK_SHIFT)
let checkCtrlState () = checkAsyncKeyState(VK_CONTROL)
let checkAltState () = checkAsyncKeyState(VK_MENU)
let checkWinState () = checkAsyncKeyState(VK_LWIN) || checkAsyncKeyState(VK_RWIN)
let checkEscState () = checkAsyncKeyState(VK_ESCAPE)
// Whether the key is down now (the state of the keyboard, not of the messages taken so far)
let checkKeyState (vk: int) = checkAsyncKeyState(vk)

let private initFuncs (settings: ProgramSettings.ScrollSettings) =
    addAccelIf <- if Ctx.isAccelTable() then addAccel else passInt
    swapIf <- if Ctx.isSwapScroll() then swapIfOn else swapIfOff

    reverseIfV <- if Ctx.isReverseVerticalScroll() then passInt else reverseIfFlip
    reverseIfH <- if Ctx.isReverseHorizontalScroll() then reverseIfFlip else passInt

    sendVWheel <- if settings.realWheel then sendRealVWheel else sendDirectVWheel
    sendHWheel <- if settings.realWheel then sendRealHWheel else sendDirectHWheel

    sendWheelIf <- if vhAdjusting then sendWheelVHA else sendWheelStd

let private initAccelTable () =
    accelThreshold <- Ctx.getAccelThreshold()
    accelMultiplier <- Ctx.getAccelMultiplier()

let private initSpeed (settings: ProgramSettings.ScrollSettings) =
    vSpeed <- settings.verticalSpeed
    hSpeed <- settings.horizontalSpeed
    vSpeedRest <- 0
    hSpeedRest <- 0

let private initRealWheelMode () =
    vWheelMove <- Ctx.getVWheelMove()
    hWheelMove <- Ctx.getHWheelMove()
    quickTurn <- Ctx.isQuickTurn()
    wheelDelta <- Ctx.getWheelDelta()

    startWheelCount()

let private initVhAdjusterMode () =
    fixedVHD <- NonDirection
    latestVHD <- NonDirection
    switchingThreshold <- Ctx.getSwitchingThreshold()
    switchVHDif <- if Ctx.isVhAdjusterSwitching() then switchVHD else switchVHDifNone

let private initStdMode (settings: ProgramSettings.ScrollSettings) =
    verticalThreshold <- Ctx.getVerticalThreshold()
    horizontalThreshold <- Ctx.getHorizontalThreshold()
    sendWheelStdIfHorizontal <- if settings.horizontal then sendWheelStdHorizontal else sendWheelStdNone

// What the program of a process has in a list (Ctx.ProgramLookup): by its path, or by its app (a
// packaged program, or the CoreWindow of a UWP app), each looked up only if one of its kind is in
// the list
let private findProcess (list: Ctx.ProgramLookup<'a>) (processId: uint32): 'a option =
    let byPath () = if list.HasPaths then Host.fullPathOfProcess processId |> Option.bind list.OfPath else None
    let byApp () = if list.HasApps then Host.appIdOfProcess processId |> Option.bind list.OfApp else None
    byPath () |> Option.orElseWith byApp

// What the app of a frame of a UWP app (of ApplicationFrameHost.exe) has in a list
let private findFrame (list: Ctx.ProgramLookup<'a>) (hWnd: nativeint): 'a option =
    if list.HasApps then Host.appIdOfFrame hWnd |> Option.bind list.OfApp else None

// What the program of a window has in a list (e.g. Ctx.exclusions), None if it is not in it. The
// window: one found at a point (WindowFromPoint, 0 if none; the point of the hook: physical
// coordinates, as WindowFromPoint takes them, W10Wheel being per-monitor DPI aware), the one the
// input goes to. The program of its top-level window next, if it is another: a child window can
// be of another process, e.g. the content of WebView2 (msedgewebview2.exe) in the window of an app.
// A UWP app: the window found is often of ApplicationFrameHost.exe (its frame, the top-level
// window), not of the app: the app of the frame (Host.appIdOfFrame) is looked up then. It runs in
// the hook (e.g. at a down of a trigger only): with an empty list (e.g. no program excluded, the
// default), nothing is looked up; with no app in it, only the paths.
let private findWindow (list: Ctx.ProgramLookup<'a>) (hWnd: nativeint): 'a option =
    if hWnd = IntPtr.Zero || not list.HasAny then
        None
    else
        let ofProcess pid = if pid <> 0u then findProcess list pid else None
        let pid = Host.processIdOfWindow hWnd
        ofProcess pid |> Option.orElseWith (fun () ->
            let root = Host.rootWindow hWnd
            let root = if root = IntPtr.Zero then hWnd else root
            let rootPid = if root = hWnd then pid else Host.processIdOfWindow root
            (if rootPid <> pid then ofProcess rootPid else None)
            |> Option.orElseWith (fun () -> findFrame list root))

// The window at pt is of an excluded program (Ctx.exclusions)
let isExcludedWindowAt (pt: WinAPI.POINT): bool =
    let list = Ctx.exclusions.Lookup
    list.HasAny && (findWindow list (Host.windowFromPoint pt)).IsSome

// For the keyboard trigger: the window under the cursor, where it scrolls
let isExcludedWindowAtCursor (): bool =
    if not Ctx.exclusions.Lookup.HasAny then
        false
    else
        match Host.getCursorPos () with
        | Some(pt) -> isExcludedWindowAt pt
        | None -> false

// A horizontal ScrollBar control (not a size box or grip), enabled and shown, of some size (not
// folded to none, shown still)
let private isHScrollBar (hWnd: nativeint) =
    let style = Host.windowStyle hWnd
    String.Equals(Host.className hWnd, "ScrollBar", StringComparison.OrdinalIgnoreCase)
    && style &&& (WinAPI.SBS_VERT ||| WinAPI.SBS_SIZEBOX ||| WinAPI.SBS_SIZEGRIP) = 0L
    && style &&& WinAPI.WS_DISABLED = 0L && Host.isWindowVisible hWnd
    && match Host.windowRect hWnd with
       | Some(left, top, right, bottom) -> left < right && top < bottom
       | None -> false

// The scroll bar that H-Scroll Compatibility scrolls for hWnd (the window under the cursor, that it
// would send WM_MOUSEHWHEEL to), None if none is certain: its own horizontal scroll bar
// (WS_HSCROLL, e.g. a tree view), the window itself if it is a horizontal ScrollBar control (the
// cursor on it), else the only horizontal ScrollBar control in its children and theirs, not out of
// them (e.g. the file list of Explorer: DirectUIHWND > CtrlNotifySink > ScrollBar, besides a
// vertical one). None
// if there are more (e.g. panes, each with its scroll bar: which one is the cursor's is not looked
// for), nor deeper (a window around panes), nor around it. Only the styles and the windows are
// read: no message is sent (on the input thread, to a program that may not answer).
let private hScrollTargetOf (hWnd: nativeint): HScrollTarget option =
    // Its parent gets the messages: none if it has none (e.g. destroyed: PostMessage to no window
    // posts to the thread itself, and succeeds), or if it is a top-level window
    let barControl (bar: nativeint) =
        let parent = Host.parentWindow bar
        if parent = IntPtr.Zero || Host.rootWindow bar = bar then None else Some { hWnd = parent; bar = bar }
    // Not out of the windows it is in (ws, up to the top-level window: hidden by them, shown still
    // to IsWindowVisible): its rectangle on the screen cut by their client areas (a child is shown
    // only in its parent's: not in its title bar or frame), something is left (not only overlapping
    // each, e.g. over a parent out of hWnd and hWnd, not where they overlap)
    let isIn (ws: nativeint list) (bar: nativeint) =
        let cut rect (w: nativeint) =
            match rect, Host.clientRect w with
            | Some(left, top, right, bottom), Some(wLeft, wTop, wRight, wBottom) ->
                let left, top, right, bottom = max left wLeft, max top wTop, min right wRight, min bottom wBottom
                if left < right && top < bottom then Some(left, top, right, bottom) else None
            | _ -> None
        (ws |> List.fold cut (Host.windowRect bar)).IsSome
    // In the children of hWnd, and in theirs if they are shown (in a child hidden, none is). Hidden
    // by the parents of hWnd too (e.g. a pane out of the client area of its parent).
    let onlyBarIn () =
        let children = Host.childWindows hWnd
        let rec parentsOf (w: nativeint) =
            let parent = Host.parentWindow w
            // Up to a top-level window: not the desktop (its parent, of the primary screen only)
            if parent = IntPtr.Zero || Host.rootWindow w = w then [] else parent :: parentsOf parent
        let up = hWnd :: parentsOf hWnd
        let barsOf (ws: nativeint list) (windows: nativeint list) =
            windows |> List.filter (fun b -> isHScrollBar b && isIn ws b)
        let inChildren =
            children
            |> List.filter Host.isWindowVisible
            |> List.collect (fun c -> barsOf (c :: up) (Host.childWindows c))
        match barsOf up children @ inChildren with
        | [ bar ] -> barControl bar
        | _ -> None
    if hWnd = IntPtr.Zero then
        None
    elif Host.windowStyle hWnd &&& WinAPI.WS_HSCROLL <> 0L then
        Some { hWnd = hWnd; bar = IntPtr.Zero }
    elif isHScrollBar hWnd then
        barControl hWnd
    else
        onlyBarIn ()

// When scroll mode starts: the scroll bar of H-Scroll Compatibility in the window at its start point
// (window, found when it is asked) if the horizontal scroll is used and the window is of a program
// in its list (looked up only then: with an empty list, nothing), else None (WM_MOUSEHWHEEL)
let private initHScroll (settings: ProgramSettings.ScrollSettings) (window: Lazy<nativeint>) =
    hScrollRest <- 0L
    hScrollTarget <-
        if settings.horizontal && Ctx.hScrollPrograms.Lookup.HasAny
           && (findWindow Ctx.hScrollPrograms.Lookup window.Value).IsSome then
            hScrollTargetOf window.Value
        else
            None
    if hScrollTarget.IsSome then
        let chars = Host.wheelScrollChars()
        hScrollPage <- (chars = WinAPI.WHEEL_PAGESCROLL)
        hScrollChars <- if hScrollPage then 1 else int (min chars HSCROLL_CHARS_MAX)
        Debug.WriteLine(sprintf "initHScroll: %A, %d chars, page: %b" hScrollTarget.Value hScrollChars hScrollPage)

// The settings of the scroll: those of all the programs, with those of the program of the window at
// its start point, if it has some of its own (Ctx.programSettings). Decided here for the whole
// scroll: nothing after it reads them again (Ctx), also if the cursor is over another program then.
// hasPoint: false if the start point is not known (the keyboard trigger's, if the cursor position
// cannot be read): no window then.
let initScroll (hasPoint: bool) =
    scrollStartPoint <- Ctx.getScrollStartPoint()
    // Found once, if it is needed: the program with settings and the one of H-Scroll Compatibility are
    // those of the window scrolled (found again, it could be another meanwhile, e.g. a popup)
    let window =
        lazy (if hasPoint then Host.windowFromPoint (WinAPI.POINT(fst scrollStartPoint, snd scrollStartPoint))
              else IntPtr.Zero)
    let settings =
        let common = Ctx.commonScrollSettings()
        let programs = Ctx.programSettings.Lookup
        if programs.HasAny then
            findWindow programs window.Value |> Option.map (ProgramSettings.withOverrides common)
            |> Option.defaultValue common
        else
            common
    vhAdjusting <- Ctx.usesVhAdjuster settings
    initFuncs settings

    if Ctx.isAccelTable() then
        initAccelTable()
    initSpeed settings
    if settings.realWheel then
        initRealWheelMode()

    if vhAdjusting then
        initVhAdjusterMode()
    else
        initStdMode settings

    initHScroll settings window
    Inertia.begin' (settings.inertial && not settings.realWheel)

// A wheel delta of the inertial scroll, sent where scroll mode started as those of the moves
let private sendInertia (axis: Inertia.Axis) (delta: int) =
    if Ctx.isScrollMode() then
        let sx, sy = scrollStartPoint
        let pt = WinAPI.POINT(sx, sy)
        match axis with
        | Inertia.Vertical -> sendInput pt delta MOUSEEVENTF_WHEEL 0u 0u
        | Inertia.Horizontal -> sendHWheelInput pt delta

let setInitScroll () =
    Ctx.setInitScroll initScroll
    Inertia.setSend sendInertia

// For the tests (W10Wheel.Tests)
module internal ForTests =
    // A move at a time, as RawInput gives it
    let sendWheelRawAt (time: int) (x: int) (y: int) = sendWheelRaw (uint32 time) x y
    // A move in scroll mode (at its start)
    let sendWheelRaw (x: int) (y: int) = sendWheelRaw (Ctx.getScrollStartTime()) x y

    // The presses of a button whose up has been queued and not come back to the hook yet
    // (releasesQueued). An up the sender drops (its down not sent) stays there.
    let releasesQueued (button: int): int list =
        presses.[button].releasesQueued |> Seq.map fst |> List.ofSeq

    // After closeInput: the inputs are sent again
    let reopenInput () =
        closeDone.Reset()
        Volatile.Write(closing, false)
