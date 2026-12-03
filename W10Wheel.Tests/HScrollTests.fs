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
let ``a ScrollBar beside the window under the cursor gets the messages if it is under the cursor`` () =
    reset DataID.Middle DataID.None
    // In the content area: over its scroll bar, and right of it (another pane's place)
    addHScrollPoint 100 200 CONTENT
    addHScrollPoint 400 200 CONTENT
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    scroll 100 200 [ 100 ]
    let posts = takePosted ()
    Assert.NotEmpty(posts)
    Assert.All(posts, fun (hWnd, _, bar) ->
        Assert.Equal(PANES, hWnd)
        Assert.Equal(CONTENT_HBAR, bar))
    deltaOfMove 400 200 100 |> ignore

[<Fact>]
let ``of two panes one above the other, each scrolls its own ScrollBar, and one without none`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 450 UPPER
    addHScrollPoint 100 570 LOWER
    addHScrollPoint 100 750 TOP
    addHScrollPoint 100 850 BOTTOM
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    let barsPosted (x: int) (y: int) =
        scroll x y [ 100 ]
        takePosted () |> List.map (fun (_, _, bar) -> bar) |> List.distinct
    Assert.Equal<nativeint list>([ UPPER_HBAR ], barsPosted 100 450)
    Assert.Equal<nativeint list>([ LOWER_HBAR ], barsPosted 100 570)
    Assert.Equal<nativeint list>([ BOTTOM_HBAR ], barsPosted 100 850)
    // The scroll bar under the upper pane is the lower pane's: WM_MOUSEHWHEEL
    deltaOfMove 100 750 100 |> ignore

[<Fact>]
let ``a scroll bar under a pane lower than it is that pane's, not the one above`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 1050 TOP_OF_THIN
    addHScrollPoint 100 1107 THIN
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    deltaOfMove 100 1050 100 |> ignore
    scroll 100 1107 [ 100 ]
    let posts = takePosted ()
    Assert.NotEmpty(posts)
    Assert.All(posts, fun (_, _, bar) -> Assert.Equal(THIN_HBAR, bar))

[<Fact>]
let ``a line between a pane and its scroll bar is not taken for another pane`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 1250 DIVIDED_PANE
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    scroll 100 1250 [ 100 ]
    let posts = takePosted ()
    Assert.NotEmpty(posts)
    Assert.All(posts, fun (_, _, bar) -> Assert.Equal(DIVIDED_HBAR, bar))

[<Fact>]
let ``a ScrollBar of no height under a pane is not its scroll bar`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 1450 FOLDED_PANE
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    deltaOfMove 100 1450 100 |> ignore

// The scroll bars posted to by a scroll at a point
let private barsPosted (x: int) (y: int) =
    scroll x y [ 100 ]
    takePosted () |> List.map (fun (_, _, bar) -> bar) |> List.distinct

[<Fact>]
let ``of the panes a window draws itself, the one under the cursor scrolls its own ScrollBar`` () =
    reset DataID.Middle DataID.None
    // Over the right pane, the left pane's bar found first among the children
    addHScrollPoint 200 200 SPLIT
    addHScrollPoint 50 200 SPLIT
    // Right of the scroll bars: none of them is in the columns of the cursor
    addHScrollPoint 400 200 SPLIT
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    Assert.Equal<nativeint list>([ RIGHT_HBAR ], barsPosted 200 200)
    Assert.Equal<nativeint list>([ LEFT_HBAR ], barsPosted 50 200)
    deltaOfMove 400 200 100 |> ignore

[<Fact>]
let ``of the bars in the children of a window, the nearest under the cursor, not the first found`` () =
    reset DataID.Middle DataID.None
    // In the upper pane, the lower pane's bar found first; in the lower pane
    addHScrollPoint 100 1550 SINKS
    addHScrollPoint 100 1670 SINKS
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    scroll 100 1550 [ 100 ]
    let upper = takePosted ()
    Assert.NotEmpty(upper)
    Assert.All(upper, fun (hWnd, _, bar) ->
        Assert.Equal(UPPER_SINK, hWnd)
        Assert.Equal(UPPER_SINK_HBAR, bar))
    Assert.Equal<nativeint list>([ LOWER_SINK_HBAR ], barsPosted 100 1670)

[<Fact>]
let ``a bar under the cursor in the children's children comes before one above it in the children`` () =
    reset DataID.Middle DataID.None
    // In the lower pane: the upper pane's bar, above, is a child; the lower pane's a grandchild
    addHScrollPoint 100 2070 MIXED
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    scroll 100 2070 [ 100 ]
    let posts = takePosted ()
    Assert.NotEmpty(posts)
    Assert.All(posts, fun (hWnd, _, bar) ->
        Assert.Equal(MIXED_SINK, hWnd)
        Assert.Equal(MIXED_LOWER_HBAR, bar))

[<Fact>]
let ``a row with no bar under bars of rows above scrolls none of them`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 2370 ROWS
    addHScrollPoint 100 2490 ROWS
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    // The middle row: its bar
    Assert.Equal<nativeint list>([ ROW2_HBAR ], barsPosted 100 2370)
    // The lowest row: not the bar of the middle one (nor of the upper one)
    deltaOfMove 100 2490 100 |> ignore

[<Fact>]
let ``a pane with no bar under the only bar, that of the pane above it, scrolls none`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 2650 UPPER_ONLY
    addHScrollPoint 100 2770 UPPER_ONLY
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    // The upper pane: its bar
    Assert.Equal<nativeint list>([ UPPER_ONLY_HBAR ], barsPosted 100 2650)
    // The lower pane: not the bar of the upper one (not at the top of the window)
    deltaOfMove 100 2770 100 |> ignore

[<Fact>]
let ``a pane with no bar under the only bar, in a window at its top only, scrolls none`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 2950 WRAPPED_PANES
    addHScrollPoint 100 3070 WRAPPED_PANES
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    // The upper pane: its bar
    Assert.Equal<nativeint list>([ WRAPPED_HBAR ], barsPosted 100 2950)
    // The lower pane: not the bar of the upper one (at the top of its thin window, not of the
    // window searched)
    deltaOfMove 100 3070 100 |> ignore

[<Fact>]
let ``a window with its only bar above its client area (cut off by it) scrolls none`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 3250 BAR_CUT_OFF
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    deltaOfMove 100 3250 100 |> ignore

[<Fact>]
let ``a bar out of the client area of its parent (hidden by it) is not under the cursor`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 3580 CLIPPING
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    // Not the bar hidden under the cursor: the one shown at the top of the window
    Assert.Equal<nativeint list>([ SHOWN_TOP_HBAR ], barsPosted 100 3580)

[<Fact>]
let ``the bars of the children and of theirs are compared together, the nearest under the cursor taken`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 3800 NEAR_FAR
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    // Not the bar in the window (159 pixels under): the one in its child (54 pixels under)
    Assert.Equal<nativeint list>([ NEAR_HBAR ], barsPosted 100 3800)

[<Fact>]
let ``a window with one bar at its top scrolls it, none under the cursor`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 1900 TOP_BAR_VIEW
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    scroll 100 1900 [ 100 ]
    let posts = takePosted ()
    Assert.NotEmpty(posts)
    Assert.All(posts, fun (hWnd, _, bar) ->
        Assert.Equal(TOP_BAR_VIEW, hWnd)
        Assert.Equal(TOP_HBAR, bar))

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
let ``a large delta (e.g. of a large multiplier of the custom table) keeps its direction`` () =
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
    Ctx.setHScrollPrograms [| HSCROLL_PROGRAM |]
    let expected code (lines: int) =
        List.replicate lines (LIST_SINK, code, LIST_HBAR) @ [ (LIST_SINK, WinAPI.SB_ENDSCROLL, LIST_HBAR) ]

    wheelScrollChars <- WinAPI.WHEEL_PAGESCROLL
    scroll 100 100 [ 100 ]
    let pages = d / WinAPI.WHEEL_DELTA
    Assert.NotEqual(0, pages)
    let code = if pages > 0 then WinAPI.SB_PAGERIGHT else WinAPI.SB_PAGELEFT
    Assert.Equal<(nativeint * nativeint * nativeint) list>(expected code (abs pages), takePosted ())

    let lines = d * 100 / WinAPI.WHEEL_DELTA
    let code = if lines > 0 then WinAPI.SB_LINERIGHT else WinAPI.SB_LINELEFT
    // More than 100, and more than Int32.MaxValue (negative in an Int32, not WHEEL_PAGESCROLL)
    for chars in [ 100000u; 0x80000000u; 0xFFFFFFFEu ] do
        wheelScrollChars <- chars
        scroll 100 100 [ 100 ]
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
let ``with an empty list, no program is looked up`` () =
    reset DataID.Middle DataID.None
    addHScrollPoint 100 100 LIST_VIEW
    deltaOfMove 100 100 100 |> ignore
    Assert.Equal(0, pathLookups)
