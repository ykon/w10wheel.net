module HScrollTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// H-Scroll Compatibility (Windows.initHScroll): the horizontal scroll in a program of its list
// (Ctx.hScrollPrograms) posted to a scroll bar as WM_HSCROLL, else sent as WM_MOUSEHWHEEL

open System
open Xunit
open Harness

// The deltas of the horizontal wheel sent
let private hWheels (inputs: WinAPI.MINPUT list): int list =
    inputs
    |> List.filter (fun i -> int i.mi.dwFlags &&& WinAPI.Event.MOUSEEVENTF_HWHEEL <> 0)
    |> List.map (fun i -> int i.mi.mouseData)

// A scroll of the middle trigger at a point, with the moves (as RawInput gives them) to the right
// (dx > 0) or to the left
let private scroll (x: int) (y: int) (moves: int list) =
    down Middle x y 100 |> ignore
    Assert.True(isScrolling ())
    for dx in moves do
        Windows.ForTests.sendWheelRaw dx 0
    up Middle x y 1000 |> ignore
    Assert.False(isScrolling ())

// The delta sent for a move to the right out of the list (with the settings running: e.g. the
// acceleration), and no message posted
let private deltaOfMove (x: int) (y: int) (dx: int): int =
    scroll x y [ dx ]
    let deltas = hWheels (takeSent 1 500)
    Assert.Equal(1, deltas.Length)
    Assert.Empty(takePosted ())
    deltas.Head

let private requests (code: nativeint) (posts: (nativeint * nativeint * nativeint) list) =
    posts |> List.filter (fun (_, c, _) -> c = code) |> List.length

[<Fact>]
let ``the horizontal scroll in a program of the list is posted to the ScrollBar in its window`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 100 LIST_VIEW
    let d = deltaOfMove 100 100 100

    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    scroll 100 100 [ 100 ]
    Assert.Empty(hWheels (takeSent Int32.MaxValue 100))
    // The lines of the delta, as a window scrolls for WM_MOUSEHWHEEL (3 characters a notch), to
    // the parent of the horizontal ScrollBar (not the vertical one), then the end of the scroll
    let lines = d * 3 / WinAPI.WHEEL_DELTA
    Assert.NotEqual(0, lines)
    let code = if lines > 0 then WinAPI.SB_LINERIGHT else WinAPI.SB_LINELEFT
    let expected = List.replicate (abs lines) (LIST_SINK, code, LIST_HBAR) @ [ (LIST_SINK, WinAPI.SB_ENDSCROLL, LIST_HBAR) ]
    Assert.Equal<(nativeint * nativeint * nativeint) list>(expected, takePosted ())

[<Fact>]
let ``the lines are of the delta at the horizontal scroll speed`` () =
    let linesAt speed =
        reset DataID.Middle DataID.None
        addHScrollPoint 100 100 LIST_VIEW
        Ctx.ForTests.setBoolean DataID.accelTable false
        Ctx.ForTests.setNumber DataID.verticalScrollSpeed 10
        Ctx.ForTests.setNumber DataID.horizontalScrollSpeed speed
        Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
        // A notch: 3 characters
        scroll 100 100 [ 120; 120 ]
        requests WinAPI.SB_LINERIGHT (takePosted ())
    Assert.Equal<int list>([ 3; 6; 18 ], [ for speed in [ 50; 100; 300 ] -> linesAt speed ])

[<Fact>]
let ``the reverse scroll of the horizontal direction turns the lines, not that of the vertical one`` () =
    for vertical, horizontal, code in [ true, false, WinAPI.SB_LINERIGHT; false, true, WinAPI.SB_LINELEFT ] do
        reset DataID.Middle DataID.None
        addHScrollPoint 100 100 LIST_VIEW
        Ctx.ForTests.setBoolean DataID.reverseScroll vertical
        Ctx.ForTests.setBoolean DataID.reverseHorizontalScroll horizontal
        Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
        scroll 100 100 [ 100 ]
        let lines = takePosted () |> List.filter (fun (_, c, _) -> c <> WinAPI.SB_ENDSCROLL)
        Assert.NotEmpty(lines)
        Assert.All(lines, fun (_, c, _) -> Assert.Equal(code, c))

[<Fact>]
let ``the keyboard trigger takes the window under the cursor, none if its position cannot be read`` () =
    for fails in [ false; true ] do
        reset DataID.None DataID.VK_LMENU
        addHScrollPoint 0 0 LIST_VIEW
        Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
        setCursor 0 0
        cursorFails <- fails
        keyDown VK_LMENU 100 |> ignore
        Assert.True(isScrolling ())
        Windows.ForTests.sendWheelRaw 100 0
        keyUp VK_LMENU 1000 |> ignore
        Assert.False(isScrolling ())
        Assert.Equal(fails, not (List.isEmpty (hWheels (if fails then takeSent 1 500 else takeSent Int32.MaxValue 100))))
        Assert.Equal(not fails, not (List.isEmpty (takePosted ())))

[<Fact>]
let ``a window with its own horizontal scroll bar gets the messages itself`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 100 TREE_VIEW
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    scroll 100 100 [ 100 ]
    let posts = takePosted ()
    Assert.NotEmpty(posts)
    Assert.All(posts, fun (hWnd, _, bar) ->
        Assert.Equal(TREE_VIEW, hWnd)
        Assert.Equal(IntPtr.Zero, bar))

[<Fact>]
let ``the cursor on a horizontal ScrollBar posts to its parent`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 190 LIST_HBAR
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    scroll 100 190 [ 100 ]
    let posts = takePosted ()
    Assert.NotEmpty(posts)
    Assert.All(posts, fun (hWnd, _, bar) ->
        Assert.Equal(LIST_SINK, hWnd)
        Assert.Equal(LIST_HBAR, bar))

[<Fact>]
let ``a window with more than one horizontal ScrollBar in it gets WM_MOUSEHWHEEL`` () =
    reset DataID.Middle DataID.None
    // In the window (panes it draws itself), and in its children
    addHScrollPoint 100 200 SPLIT
    addHScrollPoint 100 1550 SINKS
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    deltaOfMove 100 200 100 |> ignore
    deltaOfMove 100 1550 100 |> ignore

[<Fact>]
let ``a ScrollBar out of its parent window (hidden by it) is not taken`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 1950 OUT_VIEW
    // Over both its parent and the window, not where they overlap
    addHScrollPoint 100 2250 SPAN_VIEW
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    deltaOfMove 100 1950 100 |> ignore
    deltaOfMove 100 2250 100 |> ignore

[<Fact>]
let ``a ScrollBar in the title bar of its parent window (hidden by it) is not counted`` () =
    reset DataID.Middle DataID.None
    // Out of the client area of the window, in its rectangle: the one shown is the only one
    addHScrollPoint 100 2700 TITLE_VIEW
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    scroll 100 2700 [ 100 ]
    let posts = takePosted ()
    Assert.NotEmpty(posts)
    Assert.All(posts, fun (hWnd, _, bar) ->
        Assert.Equal(TITLE_VIEW, hWnd)
        Assert.Equal(SHOWN_HBAR, bar))

[<Fact>]
let ``a ScrollBar hidden by a parent of the window (the window out of it) is not counted`` () =
    reset DataID.Middle DataID.None
    // In the window, out of the client area of its parent: the one shown is the only one
    addHScrollPoint 100 3050 CLIP_VIEW
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    scroll 100 3050 [ 100 ]
    let posts = takePosted ()
    Assert.NotEmpty(posts)
    Assert.All(posts, fun (hWnd, _, bar) ->
        Assert.Equal(CLIP_VIEW, hWnd)
        Assert.Equal(CLIP_SHOWN_HBAR, bar))

[<Fact>]
let ``a ScrollBar beside the window, or deeper in it than its children's children, is not looked for`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 200 CONTENT
    addHScrollPoint 100 100 DEEP
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    deltaOfMove 100 200 100 |> ignore
    deltaOfMove 100 100 100 |> ignore

[<Fact>]
let ``the window found in the list is the one scrolled, not another found there after it`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 100 LIST_VIEW
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    // A window of another program with a scroll bar of its own shown there once the window has
    // been found (e.g. a popup)
    replaceAfterLookup 100 100 OTHER_TREE
    scroll 100 100 [ 100 ]
    let posts = takePosted ()
    Assert.NotEmpty(posts)
    Assert.All(posts, fun (hWnd, _, bar) ->
        Assert.Equal(LIST_SINK, hWnd)
        Assert.Equal(LIST_HBAR, bar))

[<Fact>]
let ``a large delta (e.g. of a large multiplier of the custom table) keeps its direction, and posts no more than 100 lines`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 100 LIST_VIEW
    let d = deltaOfMove 100 100 100
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    // A delta (2,000,000,000 or more) times 2 characters: more than an Int32, negative in one. A
    // few posted, then posting fails (not millions of them).
    wheelScrollChars <- 2u
    postsLeft <- 5
    scroll 100 100 [ 2000000000 ]
    let posts = takePosted ()
    Assert.Equal(5, posts.Length)
    let code = if d > 0 then WinAPI.SB_LINERIGHT else WinAPI.SB_LINELEFT
    Assert.All(posts, fun (_, c, _) -> Assert.Equal(code, c))

    // No more than 100 lines posted for it (not until the queue of the window is full), then
    // SB_ENDSCROLL
    postsLeft <- Int32.MaxValue
    scroll 100 100 [ 2000000000 ]
    let expected = List.replicate 100 (LIST_SINK, code, LIST_HBAR) @ [ (LIST_SINK, WinAPI.SB_ENDSCROLL, LIST_HBAR) ]
    Assert.Equal<(nativeint * nativeint * nativeint) list>(expected, takePosted ())

[<Fact>]
let ``in Real Wheel Mode, the notches of a move are posted as one delta (no more than 100 lines), else sent each as an input`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 100 LIST_VIEW
    Ctx.ForTests.setBoolean DataID.realWheelMode true
    Ctx.ForTests.setNumber DataID.hWheelMove 10
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    // 40 notches of a notch (120) each 3 lines: 120 lines
    scroll 100 100 [ 400 ]
    let posts = takePosted ()
    Assert.Equal(100, posts |> List.filter (fun (_, c, _) -> c <> WinAPI.SB_ENDSCROLL) |> List.length)
    Assert.Equal(1, requests WinAPI.SB_ENDSCROLL posts)
    Assert.Equal(WinAPI.SB_ENDSCROLL, (let (_, c, _) = List.last posts in c))
    Assert.Empty(hWheels (takeSent Int32.MaxValue 100))

    // Not posted: each notch an input of the horizontal wheel (a notch, 120), as out of the list
    postsLeft <- 0
    scroll 100 100 [ 400 ]
    let notches = hWheels (takeSent 40 500)
    Assert.Equal(40, notches.Length)
    Assert.All(notches, fun n -> Assert.Equal(WinAPI.WHEEL_DELTA, abs n))

    // The scroll bar gone: the same
    postsLeft <- Int32.MaxValue
    down Middle 100 100 100 |> ignore
    Windows.ForTests.sendWheelRaw 400 0
    Assert.NotEmpty(takePosted ())
    destroyWindow LIST_HBAR
    Windows.ForTests.sendWheelRaw 400 0
    up Middle 100 100 1000 |> ignore
    Assert.Empty(takePosted ())
    let notches = hWheels (takeSent 40 500)
    Assert.Equal(40, notches.Length)
    Assert.All(notches, fun n -> Assert.Equal(WinAPI.WHEEL_DELTA, abs n))

[<Fact>]
let ``in Real Wheel Mode, the notches of a move none of whose lines was posted are sent each as an input`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 100 LIST_VIEW
    Ctx.ForTests.setBoolean DataID.realWheelMode true
    Ctx.ForTests.setNumber DataID.horizontalThreshold 0
    Ctx.ForTests.setNumber DataID.hWheelMove 10
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    // 4 notches (from half a notch at the start), each 3 lines: posting fails after the first line
    // (the first notch's), after 4 lines (the second notch's: its others dropped)
    for postable, sent in [ 1, 3; 4, 2 ] do
        postsLeft <- postable
        scroll 100 100 [ 35 ]
        Assert.Equal(postable, (takePosted ()).Length)
        let notches = hWheels (takeSent sent 500)
        Assert.Equal(sent, notches.Length)
        Assert.All(notches, fun n -> Assert.Equal(WinAPI.WHEEL_DELTA, abs n))

[<Fact>]
let ``a ScrollBar of no size in the window is not taken before one shown`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 100 ZEROS_VIEW
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    scroll 100 100 [ 100 ]
    let posts = takePosted ()
    Assert.NotEmpty(posts)
    Assert.All(posts, fun (hWnd, _, bar) ->
        Assert.Equal(ZEROS_VIEW, hWnd)
        Assert.Equal(LIVE_BAR, bar))

[<Fact>]
let ``a size grip is not a horizontal scroll bar`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 100 GRIP_VIEW
    addHScrollPoint 200 200 GRIP
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    deltaOfMove 100 100 100 |> ignore
    deltaOfMove 200 200 100 |> ignore

[<Fact>]
let ``a ScrollBar with no parent window gets no message`` () =
    reset DataID.Middle DataID.None
    // PostMessage to no window (0) posts to the thread itself, and succeeds
    addHScrollPoint 100 100 ORPHAN_BAR
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    deltaOfMove 100 100 100 |> ignore

[<Fact>]
let ``the rest of a line is kept for the next move, and dropped by a turn`` () =
    reset DataID.Middle DataID.None
    // Small moves scroll (not under the threshold of the horizontal scroll)
    Ctx.ForTests.setNumber DataID.horizontalThreshold 0
    addHScrollPoint 100 100 LIST_VIEW
    let d = abs (deltaOfMove 100 100 30)
    let right = deltaOfMove 100 100 30 > 0

    // A character a notch: a move scrolls less than a line
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    wheelScrollChars <- 1u
    scroll 100 100 [ 30; 30; 30; 30; 30; -30 ]
    let posts = takePosted ()
    let forward, back = if right then WinAPI.SB_LINERIGHT, WinAPI.SB_LINELEFT else WinAPI.SB_LINELEFT, WinAPI.SB_LINERIGHT
    Assert.Equal(5 * d / WinAPI.WHEEL_DELTA, requests forward posts)
    Assert.Equal(d / WinAPI.WHEEL_DELTA, requests back posts)

[<Fact>]
let ``a page a notch if Windows is set so (WHEEL_PAGESCROLL), and no more than 100 characters`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 100 LIST_VIEW
    let d = deltaOfMove 100 100 100
    // A small move (not under the threshold of the horizontal scroll): its lines not more than
    // HSCROLL_LINES_MAX at 100 characters
    Ctx.ForTests.setNumber DataID.horizontalThreshold 0
    let small = deltaOfMove 100 100 30
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    let expected code (lines: int) =
        List.replicate lines (LIST_SINK, code, LIST_HBAR) @ [ (LIST_SINK, WinAPI.SB_ENDSCROLL, LIST_HBAR) ]

    wheelScrollChars <- WinAPI.WHEEL_PAGESCROLL
    scroll 100 100 [ 100 ]
    let pages = d / WinAPI.WHEEL_DELTA
    Assert.NotEqual(0, pages)
    let code = if pages > 0 then WinAPI.SB_PAGERIGHT else WinAPI.SB_PAGELEFT
    Assert.Equal<(nativeint * nativeint * nativeint) list>(expected code (abs pages), takePosted ())

    let lines = small * 100 / WinAPI.WHEEL_DELTA
    Assert.InRange(abs lines, 1, 99)
    let code = if lines > 0 then WinAPI.SB_LINERIGHT else WinAPI.SB_LINELEFT
    // More than 100, and more than Int32.MaxValue (negative in an Int32, not WHEEL_PAGESCROLL)
    for chars in [ 100000u; 0x80000000u; 0xFFFFFFFEu ] do
        wheelScrollChars <- chars
        scroll 100 100 [ 30 ]
        Assert.Equal<(nativeint * nativeint * nativeint) list>(expected code (abs lines), takePosted ())

[<Fact>]
let ``a program out of the list, or a window with no horizontal scroll bar, gets WM_MOUSEHWHEEL`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 100 LIST_VIEW
    addNoBarPoint 200 200
    Ctx.setHScrollPrograms [| @"C:\Apps\other.exe" |]
    deltaOfMove 100 100 100 |> ignore
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    deltaOfMove 200 200 100 |> ignore

[<Fact>]
let ``a message that cannot be posted sends WM_MOUSEHWHEEL, for the rest of the scroll too`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 100 LIST_VIEW
    let d = deltaOfMove 100 100 100
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    postsLeft <- 0
    scroll 100 100 [ 100; 100 ]
    Assert.Equal<int list>([ d; d ], hWheels (takeSent 2 500))
    Assert.Empty(takePosted ())

[<Fact>]
let ``a delta whose lines were posted in part is not sent again as WM_MOUSEHWHEEL`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 100 LIST_VIEW
    let d = deltaOfMove 100 100 100
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    // Many lines a move: 2 posted, then posting fails; the next move is sent as WM_MOUSEHWHEEL
    wheelScrollChars <- 20u
    Assert.True(abs (d * 20 / WinAPI.WHEEL_DELTA) > 2)
    postsLeft <- 2
    scroll 100 100 [ 100; 100 ]
    Assert.Equal(2, (takePosted ()).Length)
    Assert.Equal<int list>([ d ], hWheels (takeSent 2 500))

    // All the lines posted, SB_ENDSCROLL not: none sent again
    let lines = abs (d * 20 / WinAPI.WHEEL_DELTA)
    postsLeft <- lines
    scroll 100 100 [ 100 ]
    Assert.Equal(lines, (takePosted ()).Length)
    Assert.Empty(hWheels (takeSent Int32.MaxValue 100))

[<Fact>]
let ``a ScrollBar destroyed while scrolling gets no message, WM_MOUSEHWHEEL is sent`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 100 LIST_VIEW
    let d = deltaOfMove 100 100 100
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    down Middle 100 100 100 |> ignore
    Windows.ForTests.sendWheelRaw 100 0
    Assert.NotEmpty(takePosted ())
    // Its parent still there (posting to it succeeds), e.g. the bar made again
    destroyWindow LIST_HBAR
    Windows.ForTests.sendWheelRaw 100 0
    Windows.ForTests.sendWheelRaw 100 0
    up Middle 100 100 1000 |> ignore
    Assert.Empty(takePosted ())
    Assert.Equal<int list>([ d; d ], hWheels (takeSent 2 500))

[<Fact>]
let ``with an empty list, no program is looked up`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 100 LIST_VIEW
    deltaOfMove 100 100 100 |> ignore
    Assert.Equal(0, pathLookups)
