module DeviceFilterTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The input of two devices, a trackball that W10Wheel is used with and a mouse turned off (Devices,
// DeviceFilter), as it comes from the hook and from RawInput

open System
open Xunit
open Harness

let private BALL = nativeint 101
let private MOUSE = nativeint 202
let private BALL_ID = @"HID\VID_0001&PID_0001&REV_0100"
let private MOUSE_ID = @"HID\VID_0002&PID_0002&REV_0100"
let private MIDDLE = "MiddleTrigger"
let private LR = "LRTrigger"

// Both connected, the mouse not used for scrolling
let private setup (trigger: string) =
    reset trigger DataID.None
    connect BALL BALL_ID
    connect MOUSE MOUSE_ID
    setExcluded [ MOUSE_ID ]

// Both used, still told apart: by a third one that is not
let private useBoth () =
    connect (nativeint 303) @"HID\VID_0003&PID_0003&REV_0100"
    setExcluded [ @"HID\VID_0003&PID_0003&REV_0100" ]

let private eq (expected: Decision) (actual: Decision) = Assert.Equal(expected, actual)
let private wheelsOf (sent: WinAPI.MINPUT list) =
    sent |> List.filter (fun i -> int i.mi.dwFlags &&& (WinAPI.Event.MOUSEEVENTF_WHEEL ||| WinAPI.Event.MOUSEEVENTF_HWHEEL) <> 0)
    |> List.length
// The wheel events and the buttons sent, all of them
let private takeAll () = takeSent Int32.MaxValue 60
// At least count of them waited for (the sender thread may be late), and those after them
let private takeFrom (count: int) = takeSent count 2000 @ takeAll ()
let private scrolled () = wheelsOf (takeAll ()) > 0
let private buttonsSent () = takeAll () |> List.choose buttonOfInput
let private assertButtonsSent (expected: (Button * bool) list) =
    Assert.Equal<(Button * bool) list>(expected, takeFrom expected.Length |> List.choose buttonOfInput)
let private assertScrolled () = Assert.True(wheelsOf (takeFrom 1) > 0)
let private noButtonSent () = Assert.Equal<(Button * bool) list>([], buttonsSent ())
let private scrolling () = Assert.True(isScrolling ())
let private notScrolling () = Assert.False(isScrolling ())
let private always = WinAPI.RawInput.RIDEV_INPUTSINK ||| WinAPI.RawInput.RIDEV_DEVNOTIFY

// The registration

[<Fact>]
let ``with no device set, RawInput is registered in scroll mode only, and the hook does not look in the queue`` () =
    reset MIDDLE DataID.None
    connect BALL BALL_ID
    Assert.Equal(WinAPI.RawInput.RIDEV_REMOVE, (Devices.startScroll () |> ignore; Devices.endScroll (); rawRegistered))
    eq Suppress (down Middle 10 10 1000)
    Assert.Equal(WinAPI.RawInput.RIDEV_INPUTSINK, rawRegistered)
    eq Suppress (up Middle 10 10 2000)
    Assert.Equal(WinAPI.RawInput.RIDEV_REMOVE, rawRegistered)
    Assert.Equal(0, rawTaken)

[<Fact>]
let ``RawInput is received always while a device is not used, not while paused`` () =
    setup MIDDLE
    Assert.Equal(always, rawRegistered)
    // Scroll mode does not change it
    eq Suppress (downBy BALL Middle 10 10 1000)
    scrolling ()
    Assert.Equal(always, rawRegistered)
    eq Suppress (upBy BALL Middle 10 10 2000)
    Assert.Equal(always, rawRegistered)
    setPaused true
    Assert.Equal(WinAPI.RawInput.RIDEV_REMOVE, rawRegistered)
    setPaused false
    Assert.Equal(always, rawRegistered)
    setExcluded []
    Assert.Equal(WinAPI.RawInput.RIDEV_REMOVE, rawRegistered)

[<Fact>]
let ``RawInput is received always while the devices are shown, also in scroll mode and while paused`` () =
    reset MIDDLE DataID.None
    Devices.setShown true
    Assert.Equal(always, rawRegistered)
    setPaused true
    Assert.Equal(always, rawRegistered)
    setPaused false
    eq Suppress (down Middle 10 10 1000)
    // Closed in scroll mode: still received for it
    Devices.setShown false
    Assert.Equal(WinAPI.RawInput.RIDEV_INPUTSINK, rawRegistered)
    Devices.setShown true
    Assert.Equal(always, rawRegistered)
    Devices.setShown false
    eq Suppress (up Middle 10 10 2000)
    Assert.Equal(WinAPI.RawInput.RIDEV_REMOVE, rawRegistered)

[<Fact>]
let ``if RawInput cannot be registered, the devices are not told apart`` () =
    reset MIDDLE DataID.None
    connect MOUSE MOUSE_ID
    rawInputFails <- true
    setExcluded [ MOUSE_ID ]
    Assert.False(Devices.isFiltering ())
    // As without the devices: the trigger passes (scroll mode does not start)
    eq Pass (downBy MOUSE Middle 10 10 1000)
    eq Pass (upBy MOUSE Middle 10 10 1050)
    rawInputFails <- false
    // Registered again at the next change
    eq Suppress (down Middle 10 10 2000)
    Assert.True(Devices.isFiltering ())
    eq Suppress (up Middle 10 10 3000)

// The buttons

[<Fact>]
let ``the trigger works on the trackball, and is a button of the mouse, one after the other`` () =
    setup MIDDLE
    for time in [ 1000; 5000 ] do
        eq Pass (downBy MOUSE Middle 10 10 time)
        notScrolling ()
        eq Pass (upBy MOUSE Middle 10 10 (time + 100))
        eq Suppress (downBy BALL Middle 10 10 (time + 1000))
        scrolling ()
        eq Suppress (moveBy BALL (10, 20) (0, 30) (time + 1100))
        eq Suppress (upBy BALL Middle 10 10 (time + 2000))
        notScrolling ()
        assertScrolled ()
    Assert.Equal<(Button * bool) list>([ Middle, true; Middle, false; Middle, true; Middle, false ], 
                                       takeAppLog () |> List.filter (fun (b, _) -> b = Middle))

[<Fact>]
let ``a device not known is used for scrolling`` () =
    setup MIDDLE
    // Its ID cannot be read, or its input has no device (a touchpad)
    connectNamed (nativeint 303) None ""
    for device in [ nativeint 303; IntPtr.Zero ] do
        eq Suppress (downBy device Middle 10 10 1000)
        scrolling ()
        eq Suppress (moveBy device (10, 20) (0, 30) 1100)
        eq Suppress (upBy device Middle 10 10 2000)
        notScrolling ()
        assertScrolled ()

[<Fact>]
let ``the mouse in scroll mode: its moves and buttons are dropped, not its wheel`` () =
    setup MIDDLE
    eq Suppress (downBy BALL Middle 10 10 1000)
    eq Suppress (moveBy MOUSE (10, 40) (0, 50) 1100)
    Assert.False(scrolled ())
    eq Suppress (downBy MOUSE Left 10 10 1200)
    eq Suppress (upBy MOUSE Left 10 10 1300)
    scrolling ()
    let wheel = mouseInfo 10 10 (120u <<< 16) 0u 1350u 0UL
    Assert.NotEqual(IntPtr(1), Dispatcher.mouseProc 0 (nativeint 0x020A) wheel)
    // A button pressed now is dropped to its end, also after the scroll
    eq Suppress (downBy MOUSE Right 10 10 1400)
    eq Suppress (moveBy BALL (10, 20) (0, 30) 1500)
    assertScrolled ()
    eq Suppress (upBy BALL Middle 10 10 2000)
    notScrolling ()
    eq Suppress (upBy MOUSE Right 10 10 2100)
    // Then they pass
    eq Pass (downBy MOUSE Right 10 10 2200)
    eq Pass (upBy MOUSE Right 10 10 2300)
    noButtonSent ()

[<Fact>]
let ``a button of the mouse pressed before scroll mode is released in it`` () =
    setup MIDDLE
    eq Pass (downBy MOUSE Left 10 10 1000)
    eq Suppress (downBy BALL Middle 10 10 1100)
    scrolling ()
    eq Pass (upBy MOUSE Left 10 10 1200)
    scrolling ()
    eq Suppress (upBy BALL Middle 10 10 2000)
    notScrolling ()

[<Fact>]
let ``the locked scroll mode ends by a button of the mouse, its click dropped`` () =
    setup MIDDLE
    eq Suppress (downBy BALL Middle 10 10 1000)
    eq Suppress (upBy BALL Middle 10 10 1050)
    scrolling ()
    eq Suppress (downBy MOUSE Left 10 10 1500)
    notScrolling ()
    eq Suppress (upBy MOUSE Left 10 10 1600)
    eq Pass (downBy MOUSE Left 10 10 1700)
    eq Pass (upBy MOUSE Left 10 10 1800)

[<Fact>]
let ``the keyboard trigger scrolls by the trackball only`` () =
    reset MIDDLE DataID.VK_LMENU
    connect BALL BALL_ID
    connect MOUSE MOUSE_ID
    setExcluded [ MOUSE_ID ]
    eq Suppress (keyDown VK_LMENU 1000)
    scrolling ()
    eq Suppress (moveBy MOUSE (10, 40) (0, 50) 1100)
    Assert.False(scrolled ())
    eq Suppress (moveBy BALL (10, 40) (0, 50) 1200)
    assertScrolled ()
    eq Suppress (keyUp VK_LMENU 2000)
    notScrolling ()
    eq Pass (moveBy MOUSE (10, 40) (0, 50) 2100)

[<Fact>]
let ``Send MiddleClick does not work with the mouse`` () =
    setup MIDDLE
    Ctx.ForTests.setSendMiddleClick true
    setKeyDown 0x10 true
    eq Pass (downBy MOUSE Middle 10 10 1000)
    eq Pass (upBy MOUSE Middle 10 10 1100)
    noButtonSent ()
    eq Suppress (downBy BALL Middle 10 10 1200)
    eq Suppress (upBy BALL Middle 10 10 1300)
    assertButtonsSent [ Middle, true; Middle, false ]

[<Fact>]
let ``a button of the mouse released with Esc initializes the state, passed as its down was`` () =
    setup MIDDLE
    eq Pass (downBy MOUSE Left 10 10 1000)
    eq Suppress (downBy BALL Middle 10 10 1100)
    eq Suppress (downBy MOUSE Right 10 10 1200)
    setKeyDown 0x1B true
    eq Suppress (upBy MOUSE Right 10 10 1300)
    notScrolling ()
    eq Pass (upBy MOUSE Left 10 10 1400)

[<Fact>]
let ``the mapping is not applied to the buttons of the mouse`` () =
    setup MIDDLE
    Remap.ForTests.setConfig
        { enabled = true
          targets = [| Remap.Target.NoChange; Remap.Target.NoChange; Remap.Target.NoChange; Remap.Target.Button 1; Remap.Target.NoChange |] }
    try
        eq Pass (downBy MOUSE X1 10 10 1000)
        eq Pass (upBy MOUSE X1 10 10 1100)
        noButtonSent ()
        eq Suppress (downBy BALL X1 10 10 2000)
        eq Suppress (upBy BALL X1 10 10 2100)
        assertButtonsSent [ Right, true; Right, false ]
    finally
        Remap.ForTests.reset ()

// The double trigger

[<Fact>]
let ``the wait of the double trigger goes on with the mouse moved and clicked`` () =
    setup LR
    eq Suppress (downBy BALL Left 10 10 1000)
    eq Suppress (moveBy MOUSE (12, 14) (2, 4) 1020)
    eq Suppress (downBy MOUSE X1 10 10 1040)
    eq Suppress (upBy MOUSE X1 10 10 1060)
    // The other button of the pair, on the mouse
    eq Suppress (downBy MOUSE Right 10 10 1070)
    notScrolling ()
    eq Suppress (upBy MOUSE Right 10 10 1080)
    noButtonSent ()
    eq Suppress (downBy BALL Right 10 10 1100)
    scrolling ()
    eq Suppress (upBy BALL Left 10 10 2000)
    eq Suppress (upBy BALL Right 10 10 2010)
    notScrolling ()
    noButtonSent ()

[<Fact>]
let ``the wait of the double trigger ends by a move of the trackball`` () =
    setup LR
    eq Suppress (downBy BALL Left 10 10 1000)
    // Suppressed, and decided when its input comes
    eq Suppress (move 12 14 1020)
    Assert.NotEqual(0, EventWaiter.waitId ())
    queueRaw (rawOf BALL 0us 2 4) 1020
    deliverRaw ()
    Assert.Equal(0, EventWaiter.waitId ())
    let sent = takeSent 1 1000
    Assert.Equal<(Button * bool) list>([ Left, true ], sent |> List.choose buttonOfInput)
    eq Pass (receive (List.exactlyOne sent))
    eq Pass (moveBy BALL (20, 20) (8, 6) 1040)
    eq Pass (upBy BALL Left 20 20 1100)

[<Fact>]
let ``a move received with none held back does not end the wait`` () =
    setup LR
    // Moved before the down, received after its hook
    eq Suppress (downBy BALL Left 10 10 1000)
    queueRaw (rawOf BALL 0us 1 1) 999
    deliverRaw ()
    Assert.NotEqual(0, EventWaiter.waitId ())
    // An input with no move decides nothing
    eq Suppress (move 12 14 1020)
    queueRaw (rawOf BALL 0us 0 0) 1020
    deliverRaw ()
    Assert.NotEqual(0, EventWaiter.waitId ())
    // A position is a move, whatever it is
    queueRaw { rawOf BALL 0us 0 0 with absolute = true } 1030
    deliverRaw ()
    Assert.Equal(0, EventWaiter.waitId ())

[<Fact>]
let ``the wait past its time is over for a button of the mouse, the timer being late`` () =
    setup LR
    eq Suppress (downBy BALL Left 10 10 1000)
    eq Pass (downBy MOUSE X1 10 10 1300)
    assertButtonsSent [ Left, true ]
    eq Pass (upBy MOUSE X1 10 10 1400)

[<Fact>]
let ``the other button of the pair on the mouse starts nothing`` () =
    setup LR
    eq Pass (downBy MOUSE Left 10 10 1000)
    eq Pass (downBy MOUSE Right 10 10 1050)
    notScrolling ()
    eq Pass (upBy MOUSE Left 10 10 1100)
    eq Pass (upBy MOUSE Right 10 10 1150)

// The drag triggers

[<Fact>]
let ``a click of the drag trigger is a click with the mouse moved`` () =
    setup "RightDragTrigger"
    Ctx.ForTests.setNumber DataID.dragThreshold 3
    eq Suppress (downBy BALL Right 10 10 1000)
    eq Suppress (moveBy MOUSE (60, 60) (50, 50) 1050)
    eq Suppress (upBy BALL Right 10 10 1100)
    assertButtonsSent [ Right, true; Right, false ]
    // A move within the threshold of the trackball, one past it of the mouse
    eq Suppress (downBy BALL Right 10 10 2000)
    eq Suppress (moveBy BALL (12, 10) (2, 0) 2010)
    eq Suppress (moveBy MOUSE (60, 60) (50, 50) 2020)
    eq Suppress (upBy BALL Right 10 10 2100)
    assertButtonsSent [ Right, true; Right, false ]

[<Fact>]
let ``a drag of the trackball scrolls from the move that passes the threshold`` () =
    setup "RightDragTrigger"
    Ctx.ForTests.setNumber DataID.dragThreshold 3
    eq Suppress (downBy BALL Right 10 10 1000)
    eq Suppress (moveBy BALL (10, 12) (0, 20) 1010)
    Assert.False(scrolled ())
    eq Suppress (moveBy BALL (10, 12) (0, 20) 1020)
    assertScrolled ()
    eq Suppress (upBy BALL Right 10 10 2000)
    noButtonSent ()

[<Fact>]
let ``several moves held back are decided by one input, added up`` () =
    setup "RightDragTrigger"
    Ctx.ForTests.setNumber DataID.dragThreshold 5
    eq Suppress (downBy BALL Right 10 10 1000)
    for i in 1 .. 3 do eq Suppress (move 12 10 (1000 + i))
    queueRaw (rawOf BALL 0us 6 0) 1003
    deliverRaw ()
    eq Suppress (upBy BALL Right 10 10 1100)
    noButtonSent ()

[<Fact>]
let ``a drag released before the input of its move is a drag, not a click`` () =
    setup "RightDragTrigger"
    // Its move in the queue at the up: taken before it
    eq Suppress (downBy BALL Right 10 10 1000)
    eq Suppress (move 10 40 1050)
    queueRaw (rawOf BALL 0us 0 30) 1050
    eq Suppress (upBy BALL Right 10 10 1060)
    notScrolling ()
    Assert.Equal<(Button * bool) list>([], (let s = takeFrom 1 in Assert.True(wheelsOf s > 0); List.choose buttonOfInput s))
    // Not come at all: of the last device moved
    eq Suppress (downBy BALL Right 10 10 2000)
    eq Suppress (move 10 40 2050)
    eq Suppress (upBy BALL Right 10 10 2060)
    noButtonSent ()
    // The mouse, the last moved
    eq Pass (moveBy MOUSE (10, 10) (1, 1) 2900)
    eq Suppress (downBy BALL Right 10 10 3000)
    eq Suppress (move 10 40 3050)
    eq Suppress (upBy BALL Right 10 10 3060)
    assertButtonsSent [ Right, true; Right, false ]

[<Fact>]
let ``the moves held back in a scroll are not those of the next`` () =
    setup "RightDragTrigger"
    eq Suppress (downBy BALL Right 10 10 1000)
    eq Suppress (move 10 40 1050)
    Ctx.initState ()
    eq Suppress (downBy BALL Right 10 10 2000)
    eq Suppress (upBy BALL Right 10 10 2060)
    assertButtonsSent [ Right, true; Right, false ]

[<Fact>]
let ``the moves before the trigger do not scroll, those before its up do`` () =
    setup MIDDLE
    queueRaw (rawOf BALL 0us 0 30) 999
    eq Suppress (downBy BALL Middle 10 10 1000)
    Assert.False(scrolled ())
    queueRaw (rawOf BALL 0us 0 30) 1500
    eq Suppress (upBy BALL Middle 10 10 2000)
    assertScrolled ()
    // One after it stays in the queue
    queueButton BALL Middle true 3000
    queueRaw (rawOf BALL 0us 0 30) 3001
    eq Suppress (down Middle 10 10 3000)
    Assert.Equal(1, rawQueued ())
    deliverRaw ()
    assertScrolled ()

[<Fact>]
let ``a move sent by other software in scroll mode is not held back`` () =
    setup "RightDragTrigger"
    eq Suppress (downBy BALL Right 10 10 1000)
    eq Suppress (moveInjected 10 60 1050)
    queueRaw (rawOf BALL 0us 0 0) 1050
    eq Suppress (upBy BALL Right 10 10 1100)
    assertButtonsSent [ Right, true; Right, false ]

// Which device a button is of

[<Fact>]
let ``a button is of its device, not of the last one moved`` () =
    setup MIDDLE
    // The mouse shaken just after the trackball's button was pressed, both in the queue
    queueButton BALL Middle true 1000
    queueRaw (rawOf MOUSE 0us 1 1) 1000
    deliverRaw ()
    eq Suppress (down Middle 10 10 1000)
    scrolling ()
    eq Suppress (upBy BALL Middle 10 10 2000)
    // And the other way
    eq Pass (moveBy BALL (10, 20) (0, 10) 2900)
    eq Pass (downBy MOUSE Middle 10 10 3000)
    eq Pass (upBy MOUSE Middle 10 10 3100)

[<Fact>]
let ``a button with no input of its own is of the last device used`` () =
    setup MIDDLE
    eq Pass (moveBy MOUSE (10, 20) (0, 10) 1000)
    eq Pass (down Middle 10 10 1100)
    eq Pass (up Middle 10 10 1200)
    // Used by a button, not moved
    eq Pass (downBy BALL Left 10 10 1300)
    eq Pass (upBy BALL Left 10 10 1400)
    eq Suppress (down Middle 10 10 1500)
    eq Suppress (up Middle 10 10 2500)
    // The wheel (0x400)
    queueRaw (rawOf MOUSE 0x400us 0 0) 2600
    deliverRaw ()
    eq Pass (down Middle 10 10 2700)
    eq Pass (up Middle 10 10 2800)

[<Fact>]
let ``an old input is not taken for a later button`` () =
    setup MIDDLE
    // The hook was not called for it (e.g. on the secure desktop)
    queueButton MOUSE Middle true 1000
    deliverRaw ()
    eq Pass (moveBy BALL (10, 20) (0, 10) 1500)
    eq Suppress (down Middle 10 10 2000)
    scrolling ()
    eq Suppress (upBy BALL Middle 10 10 3000)
    // One at the same time received before the one taken goes with it
    queueButton BALL Middle true 4000
    queueButton BALL Middle false 4000
    queueButton BALL Middle true 4010
    deliverRaw ()
    eq Suppress (down Middle 10 10 4010)
    Assert.Equal(1, Devices.ForTests.recordCount ())

[<Fact>]
let ``the time of the events starting again from 0 is followed`` () =
    setup MIDDLE
    queueButton MOUSE Middle true -3
    deliverRaw ()
    queueRaw (rawOf BALL 0us 1 1) -2
    deliverRaw ()
    eq Pass (down Middle 10 10 4)
    eq Pass (upBy MOUSE Middle 10 10 100)

[<Fact>]
let ``a click sent by other software is not taken for one of a device`` () =
    setup MIDDLE
    let sentBy (msg: int) (time: int) =
        Dispatcher.mouseProc 0 (nativeint msg) (mouseInfo 10 10 0u 1u (uint32 time) 0UL) |> ignore
    // Its own hook takes its input away
    queueButton IntPtr.Zero Middle true 1000
    sentBy 0x0207 1000
    Assert.Equal(0, Devices.ForTests.recordCount ())
    // Still there: the hook of the mouse takes the input of the mouse, after it in the queue
    queueButton IntPtr.Zero Middle false 1010
    queueButton MOUSE Middle true 1010
    queueButton IntPtr.Zero Middle true 1010
    eq Pass (down Middle 10 10 1010)
    eq Pass (upBy MOUSE Middle 10 10 1100)
    notScrolling ()

[<Fact>]
let ``the buttons exchanged in Windows are those of the hook`` () =
    setup "RightDragTrigger"
    buttonsSwapped <- true
    // The left button of the device is the right one of Windows
    queueButton BALL Left true 1000
    eq Suppress (down Right 10 10 1000)
    scrolling ()
    queueButton BALL Left false 2000
    eq Suppress (up Right 10 10 2000)
    takeAll () |> ignore
    queueButton MOUSE Left true 3000
    eq Pass (down Right 10 10 3000)
    queueButton MOUSE Left false 3100
    eq Pass (up Right 10 10 3100)
    // Sent by other software: either of the two is taken away
    for b in [ Left; Right ] do
        queueButton IntPtr.Zero b true 4000
        Dispatcher.mouseProc 0 (nativeint 0x0204) (mouseInfo 10 10 0u 1u 4000u 0UL) |> ignore
        Assert.Equal(0, Devices.ForTests.recordCount ())

[<Fact>]
let ``the click resent by the trigger does not disturb the next button`` () =
    setup LR
    eq Suppress (downBy BALL Left 10 10 1000)
    eq Suppress (upBy BALL Left 10 10 1050)
    let sent = takeSent 2 1000
    Assert.Equal<(Button * bool) list>([ Left, true; Left, false ], sent |> List.choose buttonOfInput)
    for input, isDown in List.zip sent [ true; false ] do
        // Its time is not that of the harness (0)
        queueButton IntPtr.Zero Left isDown 0
        eq Pass (receive input)
    Assert.Equal(0, Devices.ForTests.recordCount ())
    eq Pass (downBy MOUSE Left 10 10 1100)
    eq Pass (upBy MOUSE Left 10 10 1150)

// Both at the same time

[<Fact>]
let ``the same button pressed on both leaves nothing pressed`` () =
    setup MIDDLE
    // The trackball holds the scroll, the mouse presses the same button: each up is of its own down
    eq Suppress (downBy BALL Middle 10 10 1000)
    eq Suppress (downBy MOUSE Middle 10 10 1100)
    scrolling ()
    eq Suppress (upBy MOUSE Middle 10 10 1200)
    scrolling ()
    eq Suppress (upBy BALL Middle 10 10 2000)
    notScrolling ()
    // The mouse first, then the trackball: the earlier press is over
    eq Pass (downBy MOUSE Middle 10 10 3000)
    eq Suppress (downBy BALL Middle 10 10 3100)
    scrolling ()
    upBy MOUSE Middle 10 10 3200 |> ignore
    upBy BALL Middle 10 10 4000 |> ignore
    // Pressed again, all is as at first
    eq Suppress (downBy BALL Middle 10 10 5000)
    eq Suppress (upBy BALL Middle 10 10 6000)
    notScrolling ()
    eq Pass (downBy MOUSE Middle 10 10 7000)
    eq Pass (upBy MOUSE Middle 10 10 7100)

// The settings changed

[<Fact>]
let ``a device turned off or on ends scroll mode and the wait`` () =
    setup MIDDLE
    eq Suppress (downBy BALL Middle 10 10 1000)
    Ctx.ForTests.setDeviceScroll BALL_ID false
    notScrolling ()
    // Its up is that of a down suppressed
    eq Suppress (upBy BALL Middle 10 10 1100)
    eq Pass (downBy BALL Middle 10 10 1200)
    // Passed, and then on: its up passes too
    Ctx.ForTests.setDeviceScroll BALL_ID true
    eq Pass (upBy BALL Middle 10 10 1300)
    eq Suppress (downBy BALL Middle 10 10 1400)
    eq Suppress (upBy BALL Middle 10 10 2400)

    setup LR
    eq Suppress (downBy BALL Left 10 10 1000)
    Ctx.ForTests.setDeviceScroll BALL_ID false
    assertButtonsSent [ Left, true ]
    Ctx.ForTests.setDeviceScroll BALL_ID true
    Ctx.ForTests.setDeviceScroll MOUSE_ID true

[<Fact>]
let ``a down dropped has its up dropped with no device told apart any more`` () =
    setup MIDDLE
    eq Suppress (downBy BALL Middle 10 10 1000)
    eq Suppress (downBy MOUSE Left 10 10 1100)
    setExcluded []
    eq Suppress (up Left 10 10 1200)
    eq Pass (down Left 10 10 1300)
    eq Pass (up Left 10 10 1400)

// The devices

[<Fact>]
let ``the ID of a device is looked up on another thread, the device used for scrolling until then`` () =
    reset MIDDLE DataID.None
    keepApart <- true
    connect MOUSE MOUSE_ID
    setExcluded [ MOUSE_ID ]
    Assert.False(Devices.isExcluded MOUSE)
    runKept ()
    Assert.True(Devices.isExcluded MOUSE)
    // Connected again (another hDevice, the same path): known at once
    disconnect MOUSE
    Assert.False(Devices.isExcluded MOUSE)
    connect MOUSE MOUSE_ID
    Assert.True(Devices.isExcluded MOUSE)

[<Fact>]
let ``the ID of a device removed while it was looked up is not used`` () =
    reset MIDDLE DataID.None
    keepApart <- true
    connect MOUSE MOUSE_ID
    setExcluded [ MOUSE_ID ]
    disconnect MOUSE
    runKept ()
    Assert.False(Devices.isExcluded MOUSE)
    Assert.Empty(Devices.list () |> Array.filter (fun d -> d.path.IsSome))

[<Fact>]
let ``the devices removed or connected with no notice are found again`` () =
    setup MIDDLE
    eq Suppress (downBy BALL Middle 10 10 1000)
    disconnectSilently BALL
    scrolling ()
    Ctx.refreshDevices ()
    notScrolling ()
    Assert.Equal<string list>([ MOUSE_ID ], Devices.list () |> Array.map (fun d -> d.id) |> List.ofArray)

[<Fact>]
let ``an ID that could not be read is looked up again when the devices are read again, or shown`` () =
    let connected () = Devices.list () |> Array.filter (fun d -> d.path.IsSome) |> Array.map (fun d -> d.id) |> List.ofArray
    // The calls of the tests are set by the first reset
    reset MIDDLE DataID.None
    let hardwareId = Host.hardwareId
    try
        for readAgain in [ Ctx.refreshDevices; (fun () -> Devices.setShown true) ] do
            reset MIDDLE DataID.None
            setExcluded [ MOUSE_ID ]
            let mutable lookups = 0
            Host.hardwareId <- (fun _ ->
                lookups <- lookups + 1
                if lookups = 2 then failwith "lost" else None)
            keepApart <- true
            connect MOUSE MOUSE_ID
            // Not twice while it is looked up
            Ctx.refreshDevices ()
            runKept ()
            Assert.Equal(1, lookups)
            Ctx.refreshDevices ()
            runKept ()
            Assert.Equal(2, lookups)
            Assert.False(Devices.isExcluded MOUSE)
            Assert.Empty(connected ())
            Host.hardwareId <- hardwareId
            readAgain ()
            runKept ()
            Assert.True(Devices.isExcluded MOUSE)
            Assert.Equal<string list>([ MOUSE_ID ], connected ())
            eq Pass (downBy MOUSE Middle 10 10 1000)
            eq Pass (upBy MOUSE Middle 10 10 1100)
            Devices.setShown false
    finally
        Host.hardwareId <- hardwareId

[<Fact>]
let ``the devices are listed once for each ID, those set and not connected too`` () =
    reset MIDDLE DataID.None
    Devices.setShown true
    connect BALL BALL_ID
    connect MOUSE MOUSE_ID
    connect (nativeint 203) (MOUSE_ID.ToLowerInvariant())
    connect (nativeint 204) @"ROOT\RDP_MOU"
    connectNamed (nativeint 205) None ""
    setExcluded [ MOUSE_ID; "HID\\GONE" ]
    Devices.settingsChanged ()
    queueRaw (rawOf (nativeint 203) 0us 1 1) 1000
    deliverRaw ()
    let list = Devices.list () |> Array.map (fun d -> d.id, d.path.IsSome, d.isLastUsed)
    Assert.Equal<(string * bool * bool)[]>([| BALL_ID, true, false; MOUSE_ID, true, true; "HID\\GONE", false, false |], list)
    // That of Remote Desktop, set by hand in the file: as the others, connected or not
    setExcluded [ @"ROOT\rdp_mou" ]
    for isConnected in [ true; false ] do
        if not isConnected then disconnect (nativeint 204)
        let rdp = Devices.list () |> Array.filter (fun d -> DeviceSettings.sameId d.id @"ROOT\RDP_MOU")
        Assert.Equal<bool[]>([| isConnected |], rdp |> Array.map (fun d -> d.path.IsSome))
    Devices.setShown false

// A device removed

[<Fact>]
let ``the trackball removed in its scroll mode ends it, the mouse removed does not`` () =
    setup MIDDLE
    eq Suppress (downBy BALL Middle 10 10 1000)
    disconnect MOUSE
    scrolling ()
    connect MOUSE MOUSE_ID
    disconnect BALL
    notScrolling ()
    eq Pass (moveBy MOUSE (10, 20) (0, 10) 1100)
    eq Pass (downBy MOUSE Middle 10 10 1200)
    eq Pass (upBy MOUSE Middle 10 10 1300)
    connect BALL BALL_ID
    eq Suppress (downBy BALL Middle 10 10 2000)
    eq Suppress (upBy BALL Middle 10 10 2050)
    // Locked: it ends too
    scrolling ()
    disconnect BALL
    notScrolling ()

[<Fact>]
let ``the scroll mode of the keyboard goes on when a device is removed`` () =
    reset MIDDLE DataID.VK_LMENU
    connect BALL BALL_ID
    connect MOUSE MOUSE_ID
    setExcluded [ MOUSE_ID ]
    eq Suppress (keyDown VK_LMENU 1000)
    eq Suppress (downBy MOUSE X1 10 10 1100)
    disconnect BALL
    disconnect MOUSE
    scrolling ()
    eq Suppress (keyUp VK_LMENU 2000)
    notScrolling ()

[<Fact>]
let ``the trackball removed during the wait cancels it`` () =
    setup LR
    eq Suppress (downBy BALL Left 10 10 1000)
    disconnect BALL
    Assert.Equal(0, EventWaiter.waitId ())
    Assert.False(waitTimesOut ())
    noButtonSent ()
    eq Pass (downBy MOUSE Left 10 10 1100)
    eq Pass (upBy MOUSE Left 10 10 1200)
    connect BALL BALL_ID
    eq Suppress (downBy BALL Right 10 10 1300)
    notScrolling ()

[<Fact>]
let ``a down resent by the wait is released when its device is removed`` () =
    setup LR
    for received in [ true; false ] do
        eq Suppress (downBy BALL Left 10 10 1000)
        Assert.True(waitTimesOut ())
        let sent = takeSent 1 1000
        Assert.Equal<(Button * bool) list>([ Left, true ], sent |> List.choose buttonOfInput)
        if received then eq Pass (receive (List.exactlyOne sent))
        disconnect BALL
        let release = takeSent 1 1000
        Assert.Equal<(Button * bool) list>([ Left, false ], release |> List.choose buttonOfInput)
        if not received then eq Pass (receive (List.exactlyOne sent))
        eq Pass (receive (List.exactlyOne release))
        // Released once
        connect BALL BALL_ID
        eq Suppress (downBy BALL Left 10 10 2000)
        eq Suppress (upBy BALL Left 10 10 2050)
        assertButtonsSent [ Left, true; Left, false ]

[<Fact>]
let ``a remapped button is released when its device is removed, those of the other are not`` () =
    setup MIDDLE
    useBoth ()
    Remap.ForTests.setConfig
        { enabled = true
          targets = [| Remap.Target.NoChange; Remap.Target.NoChange; Remap.Target.NoChange; Remap.Target.Button 1; Remap.Target.Button 0 |] }
    try
        eq Suppress (downBy MOUSE X1 10 10 1000)
        eq Suppress (downBy BALL X2 10 10 1100)
        assertButtonsSent [ Right, true; Left, true ]
        disconnect MOUSE
        assertButtonsSent [ Right, false ]
        eq Suppress (upBy BALL X2 10 10 1200)
        assertButtonsSent [ Left, false ]
    finally
        Remap.ForTests.reset ()

[<Fact>]
let ``only the button of the press now is released when its device is removed, not that of an earlier one`` () =
    setup "LX1Trigger"
    useBoth ()
    // Resent alone, the state initialized before its up, which passes: nothing is left of it
    eq Suppress (downBy BALL X1 10 10 1000)
    Assert.True(waitTimesOut ())
    let sent = takeSent 1 1000
    Assert.Equal<(Button * bool) list>([ X1, true ], sent |> List.choose buttonOfInput)
    eq Pass (receive (List.exactlyOne sent))
    Ctx.initState ()
    eq Pass (upBy BALL X1 10 10 1500)
    // The same button of the mouse, remapped (not held back by the trigger)
    Ctx.ForTests.setTrigger DataID.LR
    Remap.ForTests.setConfig
        { enabled = true
          targets = [| Remap.Target.NoChange; Remap.Target.NoChange; Remap.Target.NoChange; Remap.Target.Button 1; Remap.Target.NoChange |] }
    try
        eq Suppress (downBy MOUSE X1 10 10 2000)
        assertButtonsSent [ Right, true ]
        disconnect MOUSE
        assertButtonsSent [ Right, false ]
    finally
        Remap.ForTests.reset ()

[<Fact>]
let ``the scroll mode of the double trigger pressed on two devices ends when either is removed`` () =
    for removed, left in [ BALL, MOUSE; MOUSE, BALL ] do
        setup LR
        useBoth ()
        eq Suppress (downBy BALL Left 10 10 1000)
        eq Suppress (downBy MOUSE Right 10 10 1050)
        scrolling ()
        disconnect (nativeint 303)
        scrolling ()
        disconnect removed
        notScrolling ()
        // The other button, still pressed, then clicks of the device that remains
        eq Suppress (upBy left (if left = MOUSE then Right else Left) 10 10 2000)
        for button, time in [ Middle, 3000; X1, 3200 ] do
            eq Pass (downBy left button 10 10 time)
            eq Pass (upBy left button 10 10 (time + 50))
        // The trigger works on it alone
        eq Suppress (downBy left Left 10 10 4000)
        eq Suppress (downBy left Right 10 10 4050)
        scrolling ()
        eq Suppress (upBy left Left 10 10 5000)
        eq Suppress (upBy left Right 10 10 5050)
        notScrolling ()
        noButtonSent ()

[<Fact>]
let ``the scroll mode ends by its own button also after another device was removed with one pressed`` () =
    let OTHER = nativeint 303
    for trigger, buttons in [ MIDDLE, [ Middle ]; "RightDragTrigger", [ Right ]; LR, [ Left; Right ] ] do
        setup trigger
        connect OTHER @"HID\VID_0003&PID_0003&REV_0100"
        buttons |> List.iteri (fun i b -> eq Suppress (downBy BALL b 10 10 (1000 + 50 * i)))
        scrolling ()
        eq Suppress (moveBy BALL (40, 40) (30, 30) 1100)
        eq Pass (downBy OTHER X1 10 10 1200)
        disconnect OTHER
        scrolling ()
        buttons |> List.iteri (fun i b -> eq Suppress (upBy BALL b 10 10 (3000 + 50 * i)))
        notScrolling ()
        eq Pass (moveBy BALL (20, 20) (10, 10) 3200)
        noButtonSent ()

[<Fact>]
let ``the button pressed now is not released for a press that ended while the devices were not told apart`` () =
    for reopened in [ false; true ] do
        setup MIDDLE
        Devices.setShown true
        Remap.ForTests.setConfig
            { enabled = true
              targets = [| Remap.Target.NoChange; Remap.Target.NoChange; Remap.Target.NoChange; Remap.Target.Button 1; Remap.Target.NoChange |] }
        try
            eq Suppress (downBy BALL X1 10 10 1000)
            assertButtonsSent [ Right, true ]
            // The last device not used is used
            setExcluded []
            if reopened then Devices.setShown false
            eq Suppress (upBy BALL X1 10 10 1500)
            assertButtonsSent [ Right, false ]
            eq Suppress (downBy MOUSE X1 10 10 2000)
            assertButtonsSent [ Right, true ]
            Devices.setShown true
            disconnect BALL
            noButtonSent ()
            eq Suppress (upBy MOUSE X1 10 10 3000)
            assertButtonsSent [ Right, false ]
        finally
            Remap.ForTests.reset ()
            Devices.setShown false
