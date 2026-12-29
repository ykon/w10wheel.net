module UpdateCheckTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The check for a newer version (UpdateCheck): GitHub is never asked, the answers are given by the
// tests

open System
open System.Collections.Concurrent
open System.Drawing
open System.Net
open System.Runtime.ExceptionServices
open System.Threading
open System.Threading.Tasks
open System.Windows.Forms
open Xunit
open UpdateCheck

let private RELEASE = "https://github.com/ykon/w10wheel.net/releases/tag/"

let private versionAt (url: string) =
    releasedVersion HttpStatusCode.OK (Uri url) |> Option.map string

[<Theory>]
[<InlineData("https://github.com/ykon/w10wheel.net/releases/tag/v2.23.0", "2.23.0")>]
// A renamed repository: GitHub redirects to its new name
[<InlineData("https://github.com/someone/wheel/releases/tag/v3.0.10", "3.0.10")>]
[<InlineData("https://github.com/ykon/w10wheel.net/releases/tag/v02.24.0", "2.24.0")>]
let ``the version is read from the address of the release`` (url: string, version: string) =
    Assert.Equal(Some version, versionAt url)

[<Theory>]
// No release, not redirected
[<InlineData("https://github.com/ykon/w10wheel.net/releases")>]
[<InlineData("https://github.com/ykon/w10wheel.net/releases/latest")>]
// Not GitHub
[<InlineData("https://example.com/ykon/w10wheel.net/releases/tag/v2.24.0")>]
[<InlineData("https://github.com.example.com/ykon/w10wheel.net/releases/tag/v2.24.0")>]
[<InlineData("http://github.com/ykon/w10wheel.net/releases/tag/v2.24.0")>]
[<InlineData("https://github.com:8443/ykon/w10wheel.net/releases/tag/v2.24.0")>]
// Not the whole path
[<InlineData("https://github.com/login/ykon/w10wheel.net/releases/tag/v2.24.0")>]
[<InlineData("https://github.com/ykon/w10wheel.net/releases/tag/v2.24.0/more")>]
[<InlineData("https://github.com/login?return_to=/ykon/w10wheel.net/releases/tag/v2.24.0")>]
let ``another address has no version`` (url: string) =
    Assert.Equal(None, versionAt url)

[<Theory>]
[<InlineData("2.24.0")>]
[<InlineData("v2.7")>]
[<InlineData("v2.24.0-beta")>]
[<InlineData("v2.24.0.1")>]
[<InlineData("v+2.24.0")>]
[<InlineData("v2.24.99999999999")>]
let ``another form of the tag has no version`` (tag: string) =
    Assert.Equal(None, versionAt (RELEASE + tag))

[<Theory>]
[<InlineData(HttpStatusCode.Found)>]
[<InlineData(HttpStatusCode.Forbidden)>]
[<InlineData(HttpStatusCode.NotFound)>]
[<InlineData(HttpStatusCode.InternalServerError)>]
let ``an error has no version, also at the address of a release`` (status: HttpStatusCode) =
    Assert.Equal(None, releasedVersion status (Uri(RELEASE + "v2.24.0")))

// The checks of a Checker, answered by the test in any order; what is posted runs in run, on the
// thread of the test
type private Answers() =
    let posted = new BlockingCollection<unit -> unit>()
    let asked = new BlockingCollection<TaskCompletionSource<Version option> * CancellationToken>()
    member _.Fetch (cancel: CancellationToken) =
        let answer = TaskCompletionSource<Version option>(TaskCreationOptions.RunContinuationsAsynchronously)
        asked.Add((answer, cancel))
        answer.Task
    member _.Post (f: unit -> unit) = posted.Add f
    // The next check asked (on another thread)
    member _.Next () =
        let mutable check = Unchecked.defaultof<_>
        Assert.True(asked.TryTake(&check, TimeSpan.FromSeconds 10.0), "Not asked")
        check
    member _.Run () =
        let mutable f = Unchecked.defaultof<_>
        Assert.True(posted.TryTake(&f, TimeSpan.FromSeconds 10.0), "Not posted")
        f ()
    member _.AskedCount = asked.Count

let private checkerOf (current: string) (answers: Answers) (changed: unit -> unit) =
    Checker(Version.Parse current, answers.Fetch, answers.Post, changed)

let private stateFor (current: string) (latest: string) =
    let answers = Answers()
    let checker = checkerOf current answers ignore
    checker.Start()
    let answer, _ = answers.Next()
    answer.SetResult(Some(Version.Parse latest))
    answers.Run()
    checker.State

[<Fact>]
let ``the versions are compared as numbers`` () =
    Assert.Equal(Newer(Version(2, 23, 0)), stateFor "2.9.0" "2.23.0")
    Assert.Equal(NoNewer, stateFor "2.23.0" "2.9.0")
    Assert.Equal(NoNewer, stateFor "2.23.0" "2.23.0")
    Assert.Equal(Newer(Version(2, 23, 1)), stateFor "2.23.0" "2.23.1")

[<Fact>]
let ``the version of W10Wheel can be compared`` () =
    Assert.Equal(AppDef.PROGRAM_VERSION, string (Version.Parse AppDef.PROGRAM_VERSION))

[<Fact>]
let ``a check in progress is not started again`` () =
    let answers = Answers()
    let mutable changes = 0
    let checker = checkerOf "2.23.0" answers (fun () -> changes <- changes + 1)
    Assert.Equal(NotChecked, checker.State)
    checker.Start()
    let answer, _ = answers.Next()
    Assert.Equal(Checking, checker.State)
    checker.Start()
    Assert.Equal(1, changes)
    answer.SetResult(Some(Version(2, 24, 0)))
    answers.Run()
    Assert.Equal(Newer(Version(2, 24, 0)), checker.State)
    Assert.Equal(2, changes)
    Assert.Equal(0, answers.AskedCount)

[<Fact>]
let ``a check that fails replaces the result before it`` () =
    let answers = Answers()
    let checker = checkerOf "2.23.0" answers ignore
    let check (set: TaskCompletionSource<Version option> -> unit) =
        checker.Start()
        Assert.Equal(Checking, checker.State)
        set (fst (answers.Next()))
        answers.Run()
        checker.State
    let newer = Newer(Version(2, 24, 0))
    Assert.Equal(newer, check (fun a -> a.SetResult(Some(Version(2, 24, 0)))))
    // An answer not as expected, an error (e.g. no connection), the timeout
    Assert.Equal(Failed, check (fun a -> a.SetResult None))
    Assert.Equal(newer, check (fun a -> a.SetResult(Some(Version(2, 24, 0)))))
    Assert.Equal(Failed, check (fun a -> a.SetException(Http.HttpRequestException "No such host")))
    Assert.Equal(Failed, check (fun a -> a.SetCanceled()))

[<Fact>]
let ``an exception before the request is a failure`` () =
    let answers = Answers()
    let checker = Checker(Version(2, 23, 0), (fun _ -> failwith "Not started"), answers.Post, ignore)
    checker.Start()
    answers.Run()
    Assert.Equal(Failed, checker.State)

[<Fact>]
let ``a check cleared is canceled, and its late answer dropped`` () =
    let answers = Answers()
    let mutable changes = 0
    let checker = checkerOf "2.23.0" answers (fun () -> changes <- changes + 1)
    checker.Start()
    let first, cancel = answers.Next()
    checker.Clear()
    Assert.True(cancel.IsCancellationRequested)
    Assert.Equal(NotChecked, checker.State)
    // Another at once, not waiting for the first
    checker.Start()
    let second, _ = answers.Next()
    Assert.Equal(2, changes)
    first.SetResult(Some(Version(9, 0, 0)))
    answers.Run()
    Assert.Equal(Checking, checker.State)
    Assert.Equal(2, changes)
    second.SetResult(Some(Version(2, 23, 0)))
    answers.Run()
    Assert.Equal(NoNewer, checker.State)
    // Nothing in progress: the result only
    checker.Clear()
    Assert.Equal(NotChecked, checker.State)

// The card of the check in the settings dialog (Ctx.addUpdateCheck), shown hidden and never activated
// (SettingsForm.showHiddenForTests)

let private runOnSta (action: unit -> unit) =
    let mutable err: exn option = None
    let t = Thread(fun () ->
        try action ()
        with e -> err <- Some e)
    t.SetApartmentState(ApartmentState.STA)
    t.Start()
    t.Join()
    err |> Option.iter (fun e -> ExceptionDispatchInfo.Capture(e).Throw())

let private pump () =
    for _ in 1 .. 5 do
        Application.DoEvents()
        Thread.Sleep(10)

let rec private all (c: Control) : Control seq =
    seq {
        yield c
        for child in c.Controls do yield! all child }

let private NEWER = "Version {0} is available"

// A dialog with the check on its second page, as About: its answers, and how many times the page of
// the release has been opened. conv: the language.
let private withCheck (conv: string -> string) (test: SettingsForm.SettingsDialog -> Answers -> (unit -> int) -> unit) =
    runOnSta (fun () ->
        SettingsForm.showHiddenForTests <- true
        let d = SettingsForm.SettingsDialog(conv)
        d.AddPage("General").AddCheck("Setting", (fun () -> true), ignore)
        let about = d.AddPage "About"
        about.AddInfo("W10Wheel.NET", [ "Version", (fun () -> "2.23.0") ])
        let answers = Answers()
        let mutable opened = 0
        Ctx.addUpdateCheck d about conv (Version(2, 23, 0)) answers.Fetch answers.Post (fun () -> opened <- opened + 1)
        about.AddInfo("Libraries", [ "Library", (fun () -> "MIT") ])
        d.SelectPage "About"
        d.Show()
        try
            pump ()
            test d answers (fun () -> opened)
        finally
            d.Form.Dispose())

let private buttonOf (form: Form) (text: string) =
    all form |> Seq.pick (function :? Button as b when b.Text = text -> Some b | _ -> None)

// The label shown that has the text, if any
let private shownLabel (form: Form) (text: string) =
    // Its lines broken between words (wrapBalanced)
    all form |> Seq.tryPick (function :? Label as l when l.Visible && l.Text.Replace("\n", " ") = text -> Some l | _ -> None)

let private isShown (form: Form) (text: string) = (shownLabel form text).IsSome

let private answer (answers: Answers) (latest: Version option) =
    (fst (answers.Next())).SetResult latest
    answers.Run()
    pump ()

let private press (form: Form) (text: string) =
    (buttonOf form text).PerformClick()
    pump ()

[<Fact>]
let ``the result is shown in the card of the button`` () =
    withCheck id (fun d answers opened ->
        let form = d.Form
        let check = buttonOf form "Check for updates"
        let results = [ "Checking for updates..."; "W10Wheel is up to date"; "Version 2.24.0 is available"
                        "Could not check for updates" ]
        let shown () = results |> List.filter (isShown form)
        let explanation = "Asks GitHub for the latest version"
        Assert.Empty(shown ())
        Assert.True(isShown form explanation)
        press form "Check for updates"
        Assert.Equal<string list>([ "Checking for updates..." ], shown ())
        // Not grayed: the focus stays on it. Pressed again, nothing more is asked.
        Assert.True(check.Enabled)
        press form "Check for updates"
        answer answers (Some(Version(2, 24, 0)))
        Assert.Equal(0, answers.AskedCount)
        Assert.Equal<string list>([ "Version 2.24.0 is available" ], shown ())
        // In place of the explanation, on the left of the button, and easier to see than it
        Assert.False(isShown form explanation)
        let result = (shownLabel form "Version 2.24.0 is available").Value
        let rec cardOf (c: Control) = match c with :? SettingsForm.Card as card -> card | _ -> cardOf c.Parent
        Assert.Same(cardOf check, cardOf result)
        Assert.True(result.Font.Bold && result.Font.Size > check.Font.Size)
        Assert.Equal(SystemColors.ControlText, result.ForeColor)
        press form "Check for updates"
        answer answers None
        Assert.Equal<string list>([ "Could not check for updates" ], shown ())
        press form "Check for updates"
        answer answers (Some(Version(2, 23, 0)))
        Assert.Equal<string list>([ "W10Wheel is up to date" ], shown ())
        // The other page and back: kept
        d.SelectPage "General"
        pump ()
        d.SelectPage "About"
        pump ()
        Assert.Equal<string list>([ "W10Wheel is up to date" ], shown ())
        // Opened only by its button
        Assert.Equal(0, opened ())
        press form "Release page"
        Assert.Equal(1, opened ()))

[<Fact>]
let ``the check ends when the dialog is closed`` () =
    withCheck id (fun d answers _ ->
        let form = d.Form
        press form "Check for updates"
        let first, cancel = answers.Next()
        form.Close()
        Assert.False(form.Visible)
        Assert.True(cancel.IsCancellationRequested)
        d.Show()
        pump ()
        Assert.False(isShown form "Checking for updates...")
        // The late answer of the check before
        first.SetResult(Some(Version(9, 0, 0)))
        answers.Run()
        pump ()
        Assert.False(isShown form "Version 9.0.0 is available")
        press form "Check for updates"
        answer answers (Some(Version(2, 24, 0)))
        Assert.True(isShown form "Version 2.24.0 is available")
        // A result too
        form.Close()
        d.Show()
        pump ()
        Assert.False(isShown form "Version 2.24.0 is available")
        Assert.True(isShown form "Asks GitHub for the latest version"))

[<Fact>]
let ``the result follows the language`` () =
    let mutable japanese = false
    let conv (s: string) = if japanese then LocaleData.get_ja s else s
    withCheck conv (fun d answers _ ->
        let form = d.Form
        let turn (b: bool) =
            japanese <- b
            d.RetextLater()
            pump ()
        press form "Check for updates"
        turn true
        Assert.True(isShown form "更新を確認しています...")
        answer answers (Some(Version(2, 24, 0)))
        Assert.True(isShown form "新しいバージョン 2.24.0 があります")
        turn false
        Assert.True(isShown form "Version 2.24.0 is available"))

// The card, its two buttons and its result are found as one, by the text of either button
[<Theory>]
[<InlineData("updates")>]
[<InlineData("release")>]
let ``the search finds the check with its result`` (query: string) =
    withCheck id (fun d answers _ ->
        let form = d.Form
        let search = all form |> Seq.pick (function :? SearchBox.SearchBox as t -> Some t | _ -> None)
        search.Text <- query
        pump ()
        Assert.True((buttonOf form "Check for updates").Visible)
        Assert.True((buttonOf form "Release page").Visible)
        // Only it
        Assert.False(isShown form "Libraries")
        press form "Check for updates"
        answer answers (Some(Version(2, 24, 0)))
        Assert.True(isShown form "Version 2.24.0 is available")
        Assert.True((buttonOf form "Release page").Enabled))

[<Fact>]
let ``the texts of the check are in Japanese`` () =
    for text in [ "Check for updates"; "Asks GitHub for the latest version"; "Checking for updates..."; "W10Wheel is up to date"
                  NEWER; "Could not check for updates"; "Release page" ] do
        Assert.NotEqual<string>(text, LocaleData.get_ja text)
    Assert.Contains("{0}", LocaleData.get_ja NEWER)
