module DialogParts

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

// The parts shared by the dialogs (MessageForm, SettingsForm, RemapForm)

open System.Drawing
open System.Windows.Forms

// The controls of the visual styles of .NET 11 (Program.main: Net11) have more padding than the
// classic ones (Classic: Application.EnableVisualStyles only)
let isModernStyles () =
    Application.DefaultVisualStylesMode <> VisualStylesMode.Classic &&
    Application.DefaultVisualStylesMode <> VisualStylesMode.Disabled

// Sets a stock icon of Windows (e.g. the shield of UAC) as the image of owner (get, set), as high
// as a line of the text of lineOf: made again only when the icon or that height changes (another
// DPI), the image it replaces disposed (and the last one with owner)
let stockIconSetter (owner: Control) (lineOf: Control) (get: unit -> Image) (set: Image -> unit) =
    let mutable shown = None
    owner.Disposed.Add(fun _ -> let i = get() in if not (isNull i) then i.Dispose())
    fun (id: StockIconId) ->
        let size = lineOf.Font.Height
        if shown <> Some(id, size) then
            use ico = SystemIcons.GetStockIcon(id, size)
            let old = get()
            set (ico.ToBitmap())
            if not (isNull old) then old.Dispose()
            shown <- Some(id, size)
