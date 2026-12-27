module UpdateCheck

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// Whether a newer version of W10Wheel has been released: asked only when the user presses the button
// of the About page (Ctx.addUpdateCheck). Nothing is downloaded, and nothing is sent but the request
// (not the version in use).

open System
open System.Diagnostics
open System.Net
open System.Net.Http
open System.Text.RegularExpressions
open System.Threading
open System.Threading.Tasks

let private TIMEOUT = TimeSpan.FromSeconds 10.0

// The version of a release from the answer to releases/latest, where its redirections ended: its page,
// /<owner>/<repository>/releases/tag/vX.Y.Z (/releases if there is no release). The status too: the
// address of a missing page (404) has the same form. The owner and the repository are not compared:
// GitHub redirects a renamed repository to its new name. The digits are checked first: Version also
// takes 2.7, 2.24.0.1 and +2.24.0.
let releasedVersion (status: HttpStatusCode) (uri: Uri): Version option =
    if status <> HttpStatusCode.OK || uri.GetLeftPart(UriPartial.Authority) <> "https://github.com" then
        None
    else
        let m = Regex.Match(uri.AbsolutePath, @"\A/[^/]+/[^/]+/releases/tag/v([0-9]+\.[0-9]+\.[0-9]+)\z")
        match m.Success, Version.TryParse(m.Groups.[1].Value) with
        | true, (true, version) -> Some version
        | _ -> None

// The version of the latest release (not a draft or a pre-release), None if the answer is not as
// expected. A client for each check: it is rarely made. The proxy is the default of HttpClient (the
// environment variables, else the settings of Windows).
let fetchLatest (cancel: CancellationToken): Task<Version option> =
    task {
        use client = new HttpClient(Timeout = TIMEOUT)
        use request = new HttpRequestMessage(HttpMethod.Head, AppDef.LATEST_RELEASE_URL)
        use! response = client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel)
        return releasedVersion response.StatusCode response.RequestMessage.RequestUri
    }

type State =
    | NotChecked
    | Checking
    // The version in use is the latest, or newer (e.g. not released yet)
    | NoNewer
    | Newer of Version
    // Why is not told (e.g. no connection): the page of the release can be opened instead
    | Failed

// A check at a time, its state read and changed on the UI thread only. fetch: fetchLatest, run on
// another thread; post: runs a function on the UI thread later; changed: called when the state has
// changed (not by Clear).
type Checker(current: Version, fetch: CancellationToken -> Task<Version option>, post: (unit -> unit) -> unit,
             changed: unit -> unit) =
    let mutable state = NotChecked
    // The check in progress (null if none): the answer of another one, ended by Clear, is dropped
    let mutable running: CancellationTokenSource = null

    let finish (check: CancellationTokenSource) (latest: Version option) =
        if obj.ReferenceEquals(check, running) then
            running <- null
            state <-
                match latest with
                | None -> Failed
                | Some v when v > current -> Newer v
                | Some _ -> NoNewer
            changed ()
        // Here, on the UI thread: disposed on the other one, Clear could cancel it after that
        check.Dispose()

    member _.State = state

    // Nothing if a check is in progress
    member _.Start () =
        if isNull running then
            let check = new CancellationTokenSource()
            running <- check
            state <- Checking
            changed ()
            let cancel = check.Token
            Task.Run(Func<Task>(fun () ->
                task {
                    let! latest =
                        task {
                            try
                                return! fetch cancel
                            with e ->
                                Debug.WriteLine("UpdateCheck: " + e.Message)
                                return None
                        }
                    post (fun () -> finish check latest)
                })) |> ignore

    // As before any check, the one in progress canceled: when the dialog is closed. W10Wheel runs for
    // days: an old result would be taken for that of today.
    member _.Clear () =
        let check = running
        running <- null
        state <- NotChecked
        if not (isNull check) then check.Cancel()
