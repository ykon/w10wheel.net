module CommandTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The commands as the window of the commands reads them (W10Message: the protocol shared with the
// Java and Rust versions). Only the decoding: no window is made, and none is sent to (the sender
// finds every W10Wheel running, the user's included).

open System
open System.Runtime.InteropServices
open Xunit

open W10Message

let private decode (wParam: int64) (lParam: int64) =
    W10Message.ForTests.decode (nativeint wParam) (nativeint lParam)

[<Fact>]
let ``the values of the commands are those of the protocol`` () =
    Assert.Equal(0x0FC8C5BC, W10_MESSAGE_EXIT)
    Assert.Equal(0x0FC8C5BD, W10_MESSAGE_PAUSE)
    Assert.Equal(0x0FC8C5BE, W10_MESSAGE_RELOAD_PROP)
    Assert.Equal(0x0FC8C5BF, W10_MESSAGE_INIT_STATE)
    Assert.Equal(0x0FC8C5C0, W10_MESSAGE_LOAD_PROP)
    Assert.Equal(0x0FC8C5C1, W10_MESSAGE_PAUSE_TOGGLE)

[<Fact>]
let ``each command is read from its value`` () =
    Assert.Equal(Some Exit, decode 0x0FC8C5BCL 0L)
    Assert.Equal(Some (Pause false), decode 0x0FC8C5BDL 0L)
    Assert.Equal(Some (Pause true), decode 0x1FC8C5BDL 0L)
    Assert.Equal(Some ReloadProp, decode 0x0FC8C5BEL 0L)
    Assert.Equal(Some InitState, decode 0x0FC8C5BFL 0L)
    Assert.Equal(Some PauseToggle, decode 0x0FC8C5C1L 0L)

[<Fact>]
let ``Pause is on with any of the top 4 bits`` () =
    for top in [ 0x2L; 0x4L; 0x8L; 0xFL ] do
        Assert.Equal(Some (Pause true), decode ((top <<< 28) ||| 0x0FC8C5BDL) 0L)

[<Fact>]
let ``the other commands are refused with a top bit set`` () =
    for value in [ 0x0FC8C5BCL; 0x0FC8C5BEL; 0x0FC8C5BFL; 0x0FC8C5C1L ] do
        for top in [ 0x1L; 0x8L; 0xFL ] do
            Assert.Equal(None, decode ((top <<< 28) ||| value) 0L)

[<Fact>]
let ``other values and a parameter other than 0 are refused`` () =
    for value in [ 0L; 0x0FC8C5BBL; 0x0FC8C5C0L; 0x0FC8C5C2L; 0xFFFFFFFFL; -1L; 0x1_0FC8C5BCL ] do
        Assert.Equal(None, decode value 0L)
    Assert.Equal(None, decode 0x0FC8C5BCL 1L)
    Assert.Equal(None, decode 0x0FC8C5BDL -1L)
    Assert.Equal(None, decode 0x0FC8C5C1L 1L)

// A COPYDATASTRUCT with bytes at lpData (none: null)
let private decodeData (dwData: uint64) (cbData: uint32) (bytes: byte[] option) =
    let p = Marshal.AllocHGlobal(1024)
    let data = Marshal.AllocHGlobal(Marshal.SizeOf<WinAPI.COPYDATASTRUCT>())
    try
        bytes |> Option.iter (fun b -> Marshal.Copy(b, 0, p, b.Length))
        let mutable cds = WinAPI.COPYDATASTRUCT()
        cds.dwData <- unativeint dwData
        cds.cbData <- cbData
        cds.lpData <- if bytes.IsSome then p else IntPtr.Zero
        Marshal.StructureToPtr(cds, data, false)
        W10Message.ForTests.decodeLoadProp data
    finally
        Marshal.FreeHGlobal(data)
        Marshal.FreeHGlobal(p)

[<Fact>]
let ``the name of LOAD_PROP is read from the data of WM_COPYDATA`` () =
    // As it is sent
    for name in [ "Game"; "a b"; "ゲーム用"; "x"; String('x', 255) ] do
        Assert.Equal(Some name, W10Message.ForTests.withLoadPropData name W10Message.ForTests.decodeLoadProp)
    for name in [ ""; String('x', 256) ] do
        Assert.Equal(None, W10Message.ForTests.withLoadPropData name W10Message.ForTests.decodeLoadProp)

    // Its bytes: UTF-16LE, only those of cbData
    let game = Array.append (Text.Encoding.Unicode.GetBytes("Gameboy")) (Array.zeroCreate 1000)
    let LOAD_PROP = 0x0FC8C5C0UL
    Assert.Equal(Some "Game", decodeData LOAD_PROP 8u (Some game))
    for number in [ 0UL; 0x0FC8C5BEUL; 0x0FC8C5C1UL; 0x1FC8C5C0UL; 0x1_0FC8C5C0UL; 0xFFFFFFFF_0FC8C5C0UL ] do
        Assert.Equal(None, decodeData number 8u (Some game))
    for size in [ 0u; 1u; 7u; 511u; 512u; 0x80000008u; 0xFFFFFFFEu ] do
        Assert.Equal(None, decodeData LOAD_PROP size (Some game))
    Assert.Equal(None, decodeData LOAD_PROP 8u None)
    Assert.Equal(None, W10Message.ForTests.decodeLoadProp IntPtr.Zero)

[<Fact>]
let ``only a file locked or denied is another instance running``() =
    let path = IO.Path.GetTempFileName()
    let openAlone (path: string) =
        new IO.FileStream(path, IO.FileMode.Open, IO.FileAccess.ReadWrite, IO.FileShare.None)
    try
        use _f = openAlone path
        let e = Record.Exception(fun () -> (openAlone path).Dispose())
        Assert.True(PreventMultiInstance.isConflict e)
    finally
        IO.File.Delete(path)
    Assert.True(PreventMultiInstance.isConflict (UnauthorizedAccessException()))
    let missing = Record.Exception(fun () -> (openAlone (IO.Path.Combine(path, "missing"))).Dispose())
    Assert.False(PreventMultiInstance.isConflict missing)
