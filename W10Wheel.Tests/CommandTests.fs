module CommandTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The commands as the window of the commands reads them (W10Message: the protocol shared with the
// Java and Rust versions). Only the decoding: no window is made, and none is sent to (the sender
// finds every W10Wheel running, the user's included).

open System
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

[<Fact>]
let ``each command is read from its value`` () =
    Assert.Equal(Some Exit, decode 0x0FC8C5BCL 0L)
    Assert.Equal(Some (Pause false), decode 0x0FC8C5BDL 0L)
    Assert.Equal(Some (Pause true), decode 0x1FC8C5BDL 0L)
    Assert.Equal(Some ReloadProp, decode 0x0FC8C5BEL 0L)
    Assert.Equal(Some InitState, decode 0x0FC8C5BFL 0L)

[<Fact>]
let ``Pause is on with any of the top 4 bits`` () =
    for top in [ 0x2L; 0x4L; 0x8L; 0xFL ] do
        Assert.Equal(Some (Pause true), decode ((top <<< 28) ||| 0x0FC8C5BDL) 0L)

[<Fact>]
let ``the other commands are refused with a top bit set`` () =
    for value in [ 0x0FC8C5BCL; 0x0FC8C5BEL; 0x0FC8C5BFL ] do
        for top in [ 0x1L; 0x8L; 0xFL ] do
            Assert.Equal(None, decode ((top <<< 28) ||| value) 0L)

[<Fact>]
let ``other values and a parameter other than 0 are refused`` () =
    for value in [ 0L; 0x0FC8C5BBL; 0x0FC8C5C0L; 0xFFFFFFFFL; -1L; 0x1_0FC8C5BCL ] do
        Assert.Equal(None, decode value 0L)
    Assert.Equal(None, decode 0x0FC8C5BCL 1L)
    Assert.Equal(None, decode 0x0FC8C5BDL -1L)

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
