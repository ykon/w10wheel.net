module DeviceSettingsTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The file of the settings of the devices (DeviceSettings)

open System
open System.IO
open Xunit
open Harness
open DeviceSettings

let private A = @"HID\VID_260D&PID_1001&REV_0200&MI_01&Col01"
let private B = @"HID\VID_046D&PID_C52B&REV_1201"
let private lines (s: string) = s.Split('\n') |> Array.map (fun l -> l.Trim())

// In an empty folder of the tests
let private setup () =
    reset "MiddleTrigger" "None"
    for f in Directory.GetFiles(Properties.USER_DIR) do
        File.SetAttributes(f, FileAttributes.Normal)
        File.Delete(f)

// Nothing left of a test: no device set, no file
let private inFolder (f: unit -> unit) =
    setup ()
    try
        f ()
    finally
        setup ()
        DeviceSettings.load ()

let private write (text: string) = File.WriteAllLines(getFilePath (), lines text)
let private read () = File.ReadAllLines(getFilePath ())

[<Fact>]
let ``a device is used for scrolling unless its scroll is false`` () =
    let scrolls (text: string) = parse (lines (sprintf "[%s]\n%s" A text)) |> Array.forall isScroll
    Assert.False(scrolls "scroll=false")
    Assert.False(scrolls " scroll = FALSE ")
    Assert.False(scrolls "scroll=true\nscroll=false")
    for text in [ ""; "scroll=true"; "scroll=no"; "scroll="; "scroll"; "Scroll=false"; "remap=none"; "scroll=false\nscroll=x" ] do
        Assert.True(scrolls text, text)

[<Fact>]
let ``the lines after a device already in or a line not valid are not given to another device`` () =
    for bad in [ "[]"; "[ ]"; "["; "[" + B; "[" + A.ToLowerInvariant() + "]" ] do
        let entries = parse [| "scroll=false"; "[" + A + "]"; "remap=none"; bad; "scroll=false" |]
        Assert.Equal<Entry[]>([| { id = A; lines = [ "remap=none" ] } |], entries)

[<Fact>]
let ``only the scroll of the device changed is written, the other lines as they were read`` () =
    let text = lines (sprintf "[%s]\nremap=own\nright=Midle\nnew=1\n\n[%s]\nscroll=maybe\nremap=none" A B)
    let entries = parse text
    Assert.Equal<string[]>(text, toLines entries)
    let off = withScroll (A.ToLowerInvariant()) false entries
    Assert.Equal<string[]>(lines (sprintf "[%s]\nscroll=false\nremap=own\nright=Midle\nnew=1\n\n[%s]\nscroll=maybe\nremap=none" A B),
                           toLines off)
    // On again: as it was
    Assert.Equal<string[]>(text, toLines (withScroll A true off))
    // Not changed: a value not valid stays
    Assert.Equal<string[]>(text, toLines (withScroll B true entries))
    // Changed: replaced
    Assert.Equal<string[]>(lines (sprintf "[%s]\nscroll=false\nremap=none" B),
                           (toLines (withScroll B false entries)).[5..])

[<Fact>]
let ``a device is removed with all its lines, the others as they were read`` () =
    let entries = parse (lines (sprintf "[%s]\nscroll=false\nremap=own\nnew=1\n\n[%s]\nscroll=maybe" A B))
    Assert.Equal<string[]>(lines (sprintf "[%s]\nscroll=maybe" B), toLines (without (A.ToLowerInvariant()) entries))
    Assert.Empty(without A entries |> without B)
    Assert.Empty(without A [||])

[<Fact>]
let ``a device with nothing set is not kept`` () =
    Assert.Empty(withScroll A true [||])
    Assert.Empty(withScroll A false [||] |> withScroll A true)
    // Nor read: it would be listed, and its deletion would change nothing to store
    Assert.Empty(parse (lines (sprintf "[%s]\n[%s]" A B)))
    // The lines of the same device after it are dropped still
    Assert.Empty(parse (lines (sprintf "[%s]\n[%s]\n[%s]\nscroll=false" A B A)))

[<Fact>]
let ``the file is written when a device is changed, and deleted when none is set`` () =
    inFolder (fun () ->
        DeviceSettings.load ()
        Assert.True(isLoaded ())
        Assert.False(hasExcluded ())
        setScroll A false
        Assert.True(isUnstored ())
        Assert.True(isExcluded (A.ToUpperInvariant()))
        Assert.False(isExcluded B)
        store ()
        Assert.False(isUnstored ())
        Assert.Equal<string[]>([| "[" + A + "]"; "scroll=false" |], read ())
        DeviceSettings.load ()
        Assert.True(isExcluded A)
        setScroll A true
        store ()
        Assert.False(hasExcluded ())
        Assert.False(File.Exists(getFilePath ())))

[<Fact>]
let ``nothing is stored if the file could not be read`` () =
    inFolder (fun () ->
        write (sprintf "[%s]\nscroll=false" A)
        do
            use locked = new FileStream(getFilePath (), FileMode.Open, FileAccess.Read, FileShare.None)
            DeviceSettings.load ()
        Assert.False(isLoaded ())
        Assert.False(hasExcluded ())
        setScroll B false
        store ()
        Assert.Equal<string[]>([| "[" + A + "]"; "scroll=false" |], read ()))

[<Fact>]
let ``a change that could not be stored stays, and is stored the next time`` () =
    inFolder (fun () ->
        write (sprintf "[%s]\nremap=none" A)
        DeviceSettings.load ()
        File.SetAttributes(getFilePath (), FileAttributes.ReadOnly)
        setScroll A false
        store ()
        Assert.True((getStoreError ()).IsSome)
        Assert.True(isUnstored ())
        Assert.True(isExcluded A)
        File.SetAttributes(getFilePath (), FileAttributes.Normal)
        store ()
        Assert.True((getStoreError ()).IsNone)
        Assert.Equal<string[]>([| "[" + A + "]"; "scroll=false"; "remap=none" |], read ()))
