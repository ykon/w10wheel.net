module Mouse

(*
 * Copyright (c) 2016 Yuki Ono
 * Licensed under the MIT License.
 *)

open System
open Microsoft.FSharp.Reflection

// http://stackoverflow.com/questions/1259039/what-is-the-enum-getname-equivalent-for-f-union-member
let getUnionCaseName (x:'a) = 
    match FSharpValue.GetUnionFields(x, typeof<'a>) with
    | case, _ -> case.Name

type HookInfo = WinAPI.MSLLHOOKSTRUCT

type MouseEvent =
    | LeftDown of HookInfo
    | LeftUp of HookInfo
    | RightDown of HookInfo
    | RightUp of HookInfo
    | MiddleDown of HookInfo
    | MiddleUp of HookInfo
    | X1Down of HookInfo
    | X1Up of HookInfo
    | X2Down of HookInfo
    | X2Up of HookInfo
    | Move of HookInfo
    | Cancel
    | NonEvent

    member self.Name = getUnionCaseName(self)

    member self.Info =
        match self with
        | LeftDown(info) | LeftUp(info) -> info
        | RightDown(info) | RightUp(info) -> info
        | MiddleDown(info) | MiddleUp(info) -> info
        | X1Down(info) | X1Up(info) -> info
        | X2Down(info) | X2Up(info) -> info
        | Move(info) -> info
        | _ -> raise (ArgumentException())

    member self.IsDown =
        match self with
        | LeftDown(_) | RightDown(_) | MiddleDown(_) | X1Down(_) | X2Down(_) -> true
        | _ -> false

    member self.IsUp =
        match self with
        | LeftUp(_) | RightUp(_) | MiddleUp(_) | X1Up(_) | X2Up(_) -> true
        | _ -> false

    member self.IsNone =
        match self with
        | NonEvent -> true
        | _ -> false

    member self.SameEvent me2 =
        match self, me2 with
        | LeftDown(_), LeftDown(_) | LeftUp(_), LeftUp(_) -> true
        | RightDown(_), RightDown(_) | RightUp(_), RightUp(_) -> true
        | MiddleDown(_), MiddleDown(_) | MiddleUp(_), MiddleUp(_) -> true
        | X1Down(_), X1Down(_) | X1Up(_), X1Up(_) -> true
        | X2Down(_), X2Down(_) | X2Up(_), X2Up(_)  -> true
        | _ -> false

    member self.SameButton me2 =
        match self, me2 with
        | LeftDown(_), LeftUp(_) | LeftUp(_), LeftDown(_) -> true
        | RightDown(_), RightUp(_) | RightUp(_), RightDown(_) -> true
        | MiddleDown(_), MiddleUp(_) | MiddleUp(_), MiddleDown(_) -> true
        | X1Down(_), X1Up(_) | X1Up(_), X1Down(_) -> true
        | X2Down(_), X2Up(_) | X2Up(_), X2Down(_) -> true
        | _ -> false

let (|LeftEvent|_|) (me: MouseEvent) =
    match me with
    | LeftDown(_) | LeftUp(_) -> Some(me.Info)
    | _ -> None

let (|RightEvent|_|) (me: MouseEvent) =
    match me with
    | RightDown(_) | RightUp(_) -> Some(me.Info)
    | _ -> None

let (|MiddleEvent|_|) (me: MouseEvent) =
    match me with
    | MiddleDown(_) | MiddleUp(_) -> Some(me.Info)
    | _ -> None

let (|X1Event|_|) (me: MouseEvent) =
    match me with
    | X1Down(_) | X1Up(_) -> Some(me.Info)
    | _ -> None

let (|X2Event|_|) (me: MouseEvent) =
    match me with
    | X2Down(_) | X2Up(_) -> Some(me.Info)
    | _ -> None

// The button of an event (0: left, 1: right, 2: middle, 3: X1, 4: X2), as the records by button
// are indexed (Windows, Ctx.LastFlags, EventHandler)
let buttonOf (me: MouseEvent): int =
    match me with
    | LeftEvent(_) -> 0
    | RightEvent(_) -> 1
    | MiddleEvent(_) -> 2
    | X1Event(_) -> 3
    | X2Event(_) -> 4
    | _ -> raise (ArgumentException())

type MouseClick =
    | LeftClick of HookInfo
    | RightClick of HookInfo
    | MiddleClick of HookInfo
    | X1Click of HookInfo
    | X2Click of HookInfo

    member self.Name = getUnionCaseName(self)

    member self.Info =
        match self with
        | LeftClick(info) | RightClick(info) -> info
        | MiddleClick(info) -> info
        | X1Click(info) | X2Click(info) -> info

// The click of the button of an event, at its point
let clickOf (me: MouseEvent): MouseClick =
    match me with
    | LeftEvent(info) -> LeftClick(info)
    | RightEvent(info) -> RightClick(info)
    | MiddleEvent(info) -> MiddleClick(info)
    | X1Event(info) -> X1Click(info)
    | X2Event(info) -> X2Click(info)
    | _ -> raise (ArgumentException())

type Trigger =
    | LRTrigger
    | LeftTrigger
    | RightTrigger
    | LX1Trigger
    | LX2Trigger
    | RX1Trigger
    | RX2Trigger
    | MiddleTrigger
    | X1Trigger
    | X2Trigger
    | LeftDragTrigger
    | RightDragTrigger
    | MiddleDragTrigger
    | X1DragTrigger
    | X2DragTrigger
    | NoneTrigger

    member self.Name = getUnionCaseName(self)

    member self.IsSingle =
        match self with
        | MiddleTrigger | X1Trigger | X2Trigger -> true
        | _ -> false

    // The two buttons of a double trigger (Mouse.buttonOf): those its wait takes
    member self.Pair: (int * int) option =
        match self with
        | LRTrigger | LeftTrigger | RightTrigger -> Some(0, 1)
        | LX1Trigger -> Some(0, 3)
        | LX2Trigger -> Some(0, 4)
        | RX1Trigger -> Some(1, 3)
        | RX2Trigger -> Some(1, 4)
        | _ -> None

    member self.IsDouble = self.Pair.IsSome

    // Whether a down of the button starts the wait of the double trigger: either of its pair, but
    // only the left button for the Left trigger and the right one for the Right trigger
    member self.StartsWait (button: int): bool =
        match self, self.Pair with
        | LeftTrigger, _ -> button = 0
        | RightTrigger, _ -> button = 1
        | _, Some(a, b) -> button = a || button = b
        | _, None -> false

    member self.IsDrag =
        match self with
        | LeftDragTrigger | RightDragTrigger | MiddleDragTrigger | X1DragTrigger | X2DragTrigger -> true
        | _ -> false

    member self.IsNone = self = NoneTrigger

let isXButton1 (mouseData: uint32) =
    (mouseData >>> 16) = (uint32 WinAPI.XBUTTON1)

// X1 or X2: no other X button is known (mouseData of other software could have another number)
let isXButton (mouseData: uint32) =
    isXButton1 mouseData || (mouseData >>> 16) = (uint32 WinAPI.XBUTTON2)

let getTrigger = function
    | LeftEvent(_) -> LeftTrigger
    | RightEvent(_) -> RightTrigger
    | MiddleEvent(_) -> MiddleTrigger
    | X1Event(_) -> X1Trigger
    | X2Event(_) -> X2Trigger
    | _ -> raise (ArgumentException())

// A trigger by its stored name (its union case: LRTrigger) or its short name (DataID: LR, the stored
// name without "Trigger"), as the settings file has it
let getTriggerOfStr (s: string): Trigger =
    FSharpType.GetUnionCases(typeof<Trigger>)
    |> Array.tryFind (fun c -> c.Name = s || c.Name = s + "Trigger")
    |> Option.map (fun c -> FSharpValue.MakeUnion(c, [||]) :?> Trigger)
    |> Option.defaultWith (fun () -> raise (ArgumentException(s)))

let samePoint (me1:MouseEvent) (me2:MouseEvent) =
    (me1.Info.pt.x = me2.Info.pt.x) && (me1.Info.pt.y = me2.Info.pt.y)
