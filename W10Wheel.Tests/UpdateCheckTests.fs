module UpdateCheckTests

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The check for a newer version (UpdateCheck): GitHub is never asked, the answers are given by the
// tests

open System
open System.Collections.Concurrent
open System.Net
open System.Threading
open System.Threading.Tasks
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
