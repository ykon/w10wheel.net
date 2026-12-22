module Locale

open System.Diagnostics
open System.Globalization

let getLanguage () =
    match CultureInfo.CurrentUICulture.TwoLetterISOLanguageName with
    | "ja" -> "ja" // Japanese
    | _ -> "en" // Other

let convLang lang msg =
    match lang with
    | DataID.English -> msg
    | DataID.Japanese -> LocaleData.get_ja msg
    | _ ->
        Debug.WriteLine ("Not supported language: " + lang)
        msg

// The documentation in the language
let readmeUrl lang =
    match lang with
    | DataID.Japanese -> AppDef.README_JA_URL
    | _ -> AppDef.README_URL

// For the remap targets (Remap.targetLabel): see LocaleData.get_remap_target_ja
let convRemapTarget lang msg =
    match lang with
    | DataID.Japanese -> LocaleData.get_remap_target_ja msg
    | _ -> convLang lang msg