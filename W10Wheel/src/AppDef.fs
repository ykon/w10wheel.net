module AppDef

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

let PROGRAM_NAME = "W10Wheel"
let PROGRAM_NAME_NET = "W10Wheel.NET"
let PROGRAM_VERSION = "2.24.0"

// The argument of the instance started again as administrator (Ctx.RESTART_ADMIN_ARG): it starts
// W10Wheel, unlike the other arguments starting with -- (AutoStart.isCommandArguments)
[<Literal>]
let RESTART_ADMIN_ARG = "--restartAdmin"

let PROJECT_URL = "https://github.com/ykon/w10wheel.net"
// Redirected by GitHub to the page of the latest release (UpdateCheck)
let LATEST_RELEASE_URL = PROJECT_URL + "/releases/latest"
let README_URL = PROJECT_URL + "/blob/master/README.md"
let README_JA_URL = PROJECT_URL + "/blob/master/README.ja.md"


