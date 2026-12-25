module DataID
    // Number
    [<Literal>]
    let pollTimeout = "pollTimeout"
    [<Literal>]
    let scrollLocktime = "scrollLocktime"
    [<Literal>]
    let verticalThreshold = "verticalThreshold"
    [<Literal>]
    let horizontalThreshold = "horizontalThreshold"
    [<Literal>]
    let verticalScrollSpeed = "verticalScrollSpeed"
    [<Literal>]
    let horizontalScrollSpeed = "horizontalScrollSpeed"
    [<Literal>]
    let wheelDelta = "wheelDelta"
    [<Literal>]
    let vWheelMove = "vWheelMove"
    [<Literal>]
    let hWheelMove = "hWheelMove"
    [<Literal>]
    let firstMinThreshold = "firstMinThreshold"
    [<Literal>]
    let switchingThreshold = "switchingThreshold"
    [<Literal>]
    let notchSoundVolume = "notchSoundVolume"
    [<Literal>]
    let inertialScrollStrength = "inertialScrollStrength"
    [<Literal>]
    let dragThreshold = "dragThreshold"
        
    // Boolean
    [<Literal>]
    let realWheelMode = "realWheelMode"
    [<Literal>]
    let cursorChange = "cursorChange"
    [<Literal>]
    let horizontalScroll = "horizontalScroll"
    [<Literal>]
    let reverseScroll = "reverseScroll"
    [<Literal>]
    let reverseHorizontalScroll = "reverseHorizontalScroll"
    [<Literal>]
    let quickFirst = "quickFirst"
    [<Literal>]
    let quickTurn = "quickTurn"
    [<Literal>]
    let accelTable = "accelTable"
    [<Literal>]
    let customAccelTable = "customAccelTable"
    [<Literal>]
    let draggedLock = "draggedLock"
    [<Literal>]
    let swapScroll = "swapScroll"
    [<Literal>]
    let sendMiddleClick = "sendMiddleClick"
    [<Literal>]
    let keyboardHook = "keyboardHook"
    [<Literal>]
    let vhAdjusterMode = "vhAdjusterMode"
    [<Literal>]
    let firstPreferVertical = "firstPreferVertical"
    [<Literal>]
    let pause = "pause"
    [<Literal>]
    let adminCheck = "adminCheck"
    [<Literal>]
    let notchSound = "notchSound"
    [<Literal>]
    let inertialScroll = "inertialScroll"
    [<Literal>]
    let ignoreDragWithShift = "ignoreDragWithShift"
    [<Literal>]
    let ignoreDragWithCtrl = "ignoreDragWithCtrl"
    [<Literal>]
    let ignoreDragWithAlt = "ignoreDragWithAlt"
    [<Literal>]
    let ignoreDragWithWin = "ignoreDragWithWin"
    [<Literal>]
    let reinstallHooks = "reinstallHooks"

    // String
    [<Literal>]
    let firstTrigger = "firstTrigger"
    [<Literal>]
    let accelMultiplier = "accelMultiplier"
    [<Literal>]
    let processPriority = "processPriority"
    [<Literal>]
    let targetVKCode = "targetVKCode"
    [<Literal>]
    let vhAdjusterMethod = "vhAdjusterMethod"
    [<Literal>]
    let uiLanguage = "uiLanguage"
    [<Literal>]
    let notchSoundType = "notchSoundType"
    
    // Trigger
    [<Literal>]
    let LR = "LR"
    [<Literal>]
    let Left = "Left"
    [<Literal>]
    let Right = "Right"
    [<Literal>]
    let LX1 = "LX1"
    [<Literal>]
    let LX2 = "LX2"
    [<Literal>]
    let RX1 = "RX1"
    [<Literal>]
    let RX2 = "RX2"
    [<Literal>]
    let Middle = "Middle"
    [<Literal>]
    let X1 = "X1"
    [<Literal>]
    let X2 = "X2"
    [<Literal>]
    let LeftDrag = "LeftDrag"
    [<Literal>]
    let RightDrag = "RightDrag"
    [<Literal>]
    let MiddleDrag = "MiddleDrag"
    [<Literal>]
    let X1Drag = "X1Drag"
    [<Literal>]
    let X2Drag = "X2Drag"
    [<Literal>]
    let None = "None"
    
    // Keyboard
    [<Literal>]
    let VK_TAB = "VK_TAB"
    [<Literal>]
    let VK_PAUSE = "VK_PAUSE"
    [<Literal>]
    let VK_CAPITAL = "VK_CAPITAL"
    [<Literal>]
    let VK_CONVERT = "VK_CONVERT"
    [<Literal>]
    let VK_NONCONVERT = "VK_NONCONVERT"
    [<Literal>]
    let VK_PRIOR = "VK_PRIOR"
    [<Literal>]
    let VK_NEXT = "VK_NEXT"
    [<Literal>]
    let VK_END = "VK_END"
    [<Literal>]
    let VK_HOME = "VK_HOME"
    [<Literal>]
    let VK_SNAPSHOT = "VK_SNAPSHOT"
    [<Literal>]
    let VK_INSERT = "VK_INSERT"
    [<Literal>]
    let VK_DELETE = "VK_DELETE"
    [<Literal>]
    let VK_LWIN = "VK_LWIN"
    [<Literal>]
    let VK_RWIN = "VK_RWIN"
    [<Literal>]
    let VK_APPS = "VK_APPS"
    [<Literal>]
    let VK_NUMLOCK = "VK_NUMLOCK"
    [<Literal>]
    let VK_SCROLL = "VK_SCROLL"
    [<Literal>]
    let VK_LSHIFT = "VK_LSHIFT"
    [<Literal>]
    let VK_RSHIFT = "VK_RSHIFT"
    [<Literal>]
    let VK_LCONTROL = "VK_LCONTROL"
    [<Literal>]
    let VK_RCONTROL = "VK_RCONTROL"
    [<Literal>]
    let VK_LMENU = "VK_LMENU"
    [<Literal>]
    let VK_RMENU = "VK_RMENU"
    
    // Accel
    [<Literal>]
    let customAccelThreshold = "customAccelThreshold"
    [<Literal>]
    let customAccelMultiplier = "customAccelMultiplier"
    
    // Priority
    [<Literal>]
    let High = "High"
    [<Literal>]
    let AboveNormal = "AboveNormal"
    [<Literal>]
    let Normal = "Normal"
    
    // VhAdjuster
    [<Literal>]
    let Fixed = "Fixed"
    [<Literal>]
    let Switching = "Switching"
    
    // Multiplier
    [<Literal>]
    let M5 = "M5"
    [<Literal>]
    let M6 = "M6"
    [<Literal>]
    let M7 = "M7"
    [<Literal>]
    let M8 = "M8"
    [<Literal>]
    let M9 = "M9"
    
    // NotchSound
    [<Literal>]
    let Ratchet = "Ratchet"
    [<Literal>]
    let Click = "Click"
    [<Literal>]
    let Plastic = "Plastic"
    
    // Language
    [<Literal>]
    let English = "en"
    [<Literal>]
    let Japanese = "ja"

