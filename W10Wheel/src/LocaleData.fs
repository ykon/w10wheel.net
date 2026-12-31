module LocaleData

[<Literal>]
let AdminMessage =
    "So it won't work in the windows of some programs (those running as administrator). It's highly recommended to run it as administrator."

let private JapaneseMessage =
    [
        "W10Wheel is already running. This instance will exit.", "二重起動を検出したため終了します。";
        "The lock file could not be opened", "ロックファイルを開けませんでした";
        "W10Wheel is not running as administrator", "W10Wheel は管理者として実行されていません";
        AdminMessage, "そのため、一部のプログラム (管理者として実行されているもの) のウィンドウでは機能しません。管理者として実行することを推奨します。";
        "Restart as administrator", "管理者として再起動";
        "Windows asks for permission (User Account Control)", "UAC の確認が表示されます";
        "Continue anyway", "このまま実行";
        "More info", "詳細";
        "Do not ask again", "次回から表示しない";
        "Ask to restart as administrator at startup", "起動時に管理者として再起動するか確認する";
        "Asked when W10Wheel is not running as administrator",
            "W10Wheel が管理者として実行されていない場合に確認します";

        "Auto start", "自動起動";
        "Registered for another W10Wheel.exe (turned on, it is replaced)", "別の W10Wheel.exe で登録済みです (オンにすると置き換え)";
        "Disabled in Task Scheduler (turned on, it is enabled)", "タスクスケジューラーで無効になっています (オンにすると有効化)";
        "Changed in Task Scheduler (turned on, it is repaired)", "タスクスケジューラーで変更されています (オンにすると修復)";
        "The task could not be read", "タスクを読み取れません";
        "Register", "登録";
        "Unregister", "解除";
        "W10Wheel starts as administrator when you sign in, without the confirmation of User Account Control\nRegistered as a task of Task Scheduler",
            "サインイン時に W10Wheel を管理者として起動します (UAC の確認なし)\nタスクスケジューラーのタスクとして登録します";
        "Available when W10Wheel is running as administrator", "管理者として実行中のみ登録・解除できます";
        "Register the auto start?", "自動起動を登録しますか？";
        "W10Wheel starts as administrator when this user signs in (a task of Task Scheduler).",
            "このユーザーがサインインしたときに、W10Wheel を管理者として起動します (タスクスケジューラーのタスク)。";
        "User", "ユーザー";
        "Registered now", "現在の登録";
        "Replace the auto start?", "自動起動を置き換えますか？";
        "The auto start registered for another W10Wheel.exe is replaced with this program.",
            "別の W10Wheel.exe で登録済みの自動起動を、このプログラムに置き換えます。";
        "Replace", "置き換え";
        "It starts without the confirmation of User Account Control: a folder that only administrators can change, such as Program Files, is recommended.",
            "UAC の確認なしで起動するため、Program Files など管理者のみ変更できるフォルダーへの配置を推奨します。";
        "Existing auto starts were found", "既存の自動起動が見つかりました";
        "W10Wheel cannot run twice: the existing ones are deleted.",
            "W10Wheel は二重起動できないため、既存の登録は削除します。";
        "Task Scheduler", "タスクスケジューラー";
        "Startup folder", "スタートアップフォルダー";
        "Registry (Run)", "レジストリ (Run)";
        "Task Scheduler (all users)", "タスクスケジューラー (全ユーザー)";
        "Startup folder (all users)", "スタートアップフォルダー (全ユーザー)";
        "Registry (Run, all users)", "レジストリ (Run・全ユーザー)";
        "The auto start could not be registered", "自動起動を登録できませんでした";
        "Some auto starts could not be deleted", "削除できなかった自動起動があります";
        "Unregister the auto start?", "自動起動を解除しますか？";
        "The task of W10Wheel is deleted from Task Scheduler: W10Wheel is no longer started at sign-in.",
            "タスクスケジューラーから W10Wheel のタスクを削除します。サインイン時に起動しなくなります。";
        "The auto start could not be unregistered", "自動起動を解除できませんでした";

        "Failed mouse hook install", "マウスフックのインストールに失敗しました";
        "Failed keyboard hook install", "キーボードフックのインストールに失敗しました";
        "Properties does not exist", "設定ファイルが存在しません";
        "Unknown Command", "不明なコマンド";
        "Command Error", "コマンドのエラー";
        "Specify the name of the properties", "設定ファイル名を指定してください";

        "Error", "エラー";
        "Stopped", "停止中";
        "Runnable", "実行中";

        "Properties Name", "設定ファイル名";
        "Add Properties", "設定ファイル追加";
        "Contains characters not allowed in file names", "ファイル名に使えない文字が含まれています";
        "Spaces at either end cannot be used", "前後に空白は使えません";
        "Cannot start with --", "先頭に -- は使えません";
        "Default cannot be used", "Default は使えません";
        "Properties of this name already exist", "この名前の設定ファイルは既に存在します";
        "OK", "OK";
        "Cancel", "キャンセル";
        "Invalid Name", "無効な名前";
        "Name Error", "名前のエラー";

        "Settings...", "設定...";
        "Settings", "設定";
        "Device Settings...", "デバイス設定...";
        "Device Settings", "デバイス設定";
        "Available only as administrator", "管理者として実行時のみ有効です";
        "Enable button remapping", "リマップを有効にする";
        "Left Button", "左ボタン";
        "Right Button", "右ボタン";
        "Middle Button", "中ボタン";
        "X1 Button", "X1 ボタン";
        "X2 Button", "X2 ボタン";
        // Left, Right and Middle (the remap targets) are in RemapTargetJapanese: here they would
        // also translate the Middle trigger, whose name stays English
        "X1 (Back)", "X1 (戻る)";
        "X2 (Forward)", "X2 (進む)";
        "Disable", "無効";
        "Clear", "クリア";
        "Apply", "適用";
        "Apply and Close", "適用して閉じる";
        "Discard and Close", "破棄して閉じる";
        "No Left or Right button", "左/右ボタンが存在しません";
        "No Left button", "左ボタンが存在しません";
        "No Right button", "右ボタンが存在しません";
        // Remap.conflictMessage and Remap.pausedMessage: the buttons are named as the rows of the dialog
        "Middle Button conflicts with the trigger", "中ボタンはトリガーと競合しています";
        "X1 Button conflicts with the trigger", "X1 ボタンはトリガーと競合しています";
        "X2 Button conflicts with the trigger", "X2 ボタンはトリガーと競合しています";
        "Remapping is paused: Middle Button conflicts with the trigger", "リマップ停止中: 中ボタンはトリガーと競合しています";
        "Remapping is paused: X1 Button conflicts with the trigger", "リマップ停止中: X1 ボタンはトリガーと競合しています";
        "Remapping is paused: X2 Button conflicts with the trigger", "リマップ停止中: X2 ボタンはトリガーと競合しています";
        "The mapping of a device is paused: Middle Button conflicts with the trigger", "専用のリマップを停止中: 中ボタンはトリガーと競合しています";
        "The mapping of a device is paused: X1 Button conflicts with the trigger", "専用のリマップを停止中: X1 ボタンはトリガーと競合しています";
        "The mapping of a device is paused: X2 Button conflicts with the trigger", "専用のリマップを停止中: X2 ボタンはトリガーと競合しています";
        "Device", "デバイス";
        "Remapping", "リマップ";
        "Common mapping", "共通のリマップ";
        "Own mapping", "専用のリマップ";
        "No remapping", "リマップしない";
        "Last used device: {0}", "最後に使ったデバイス: {0}";
        "The devices file contains invalid settings: this device is not remapped", "デバイスの設定のファイルに不正な値があります (このデバイスはリマップされません)";
        "The devices file could not be read: only the common mapping can be changed", "デバイスの設定のファイルを読み込めませんでした (変更できるのは共通のリマップだけです)";
        "Nothing was applied.", "変更は何も反映されていません。";
        "The mappings of the devices were saved and applied, but not the common mapping nor whether remapping is enabled.",
            "デバイス別のリマップは保存して反映しました。共通のリマップと「リマップを有効にする」の変更は反映されていません。";
        "Click Apply to save and activate changes", "「適用」を押すと設定を保存して反映します";
        "The changes could not be saved to the remap file", "リマップ設定ファイルに保存できませんでした";
        "The remap file could not be read: remapping is disabled", "リマップ設定ファイルを読み込めませんでした (リマップは無効です)";
        "The remap file contains invalid settings: remapping is disabled", "リマップ設定ファイルに不正な値があります (リマップは無効です)";
        "Do you want to save your changes?", "設定した内容を保存しますか？";
        "Discard changes and close?", "変更を破棄して閉じますか？";
        "This configuration cannot be saved. Your changes will be lost.", "この設定は保存できないため、変更内容は失われます。";
        "General", "全般";
        "Scroll", "スクロール";
        "Mouse", "マウス";
        "Mouse trigger", "マウスのトリガー";
        "Enabled", "有効";
        "Changes are applied and saved at once", "変更はすぐに反映・保存されます";
        "The properties file could not be read: changes are not saved", "設定ファイルを読み込めませんでした (変更は保存されません)";
        "The changes could not be saved to the properties file", "設定ファイルに保存できませんでした";
        "The changes could not be saved", "変更を保存できませんでした";
        "Switching loses the changes that could not be saved.", "切り替えると、保存できなかった変更は失われます。";
        "Switch", "切り替える";
        "Restarting loses the changes that could not be saved.", "再起動すると、保存できなかった変更は失われます。";
        "The properties file could not be read", "設定ファイルを読み込めませんでした";
        "Close", "閉じる";
        "Reset to defaults", "既定値に戻す";
        "Not used while Real Wheel Mode is enabled", "リアルホイールモードが有効な場合は使われません";
        "Used when Horizontal Scroll is enabled", "横スクロールが有効な場合に使われます";
        "The thresholds are not used while VH Adjuster is enabled", "縦/横スクロール調整が有効な場合、閾値は使われません";
        "Scrolling is disabled", "スクロール機能が無効になっています";
        "Not made yet", "まだ作成されていません";
        "Not used: the numbers of thresholds and multipliers differ", "使われていません: 閾値と倍率の個数が違います";
        "Not used: the thresholds must be ascending numbers of 0 or more", "使われていません: 閾値は 0 以上の昇順にしてください";
        "Not used: the multipliers must be numbers of 0 or more", "使われていません: 倍率は 0 以上の数にしてください";
        "Not used: customAccelThreshold and customAccelMultiplier are both needed",
            "使われていません: customAccelThreshold と customAccelMultiplier の両方が必要です";
        "Not used: a value is not a number", "使われていません: 数値でない値があります";
        "Loaded: {0} steps (thresholds {1} ... {2}, multipliers {3} ... {4})", "読み込み済み: {0} 段階 (閾値 {1} ... {2}、倍率 {3} ... {4})";

        // The tips of the settings dialog (from the Readme)
        "The language of the menu and the dialogs", "メニューとダイアログの言語です";
        "The priority of the process of W10Wheel", "W10Wheel のプロセスの優先度です";
        "The mouse buttons that start scroll mode\nOff: no mouse trigger (the keyboard trigger only)",
            "スクロールモードを始めるマウスのボタンです\nオフにするとマウスのトリガーを使いません (キーボードトリガーのみの場合)";
        "The trigger pressed with Shift, Ctrl or Alt sends a middle click (Middle, X1, X2 only)",
            "Shift、Ctrl、Alt キーを押しながらトリガーを押すと中クリックを送ります (Middle、X1、X2 のみ)";
        "After a drag with a Drag trigger, scroll mode stays locked", "Drag のトリガーでドラッグした後、スクロールモードに固定します";
        "A Drag trigger pressed with a key checked is not a trigger: the button works as it is (e.g. Alt + right drag of another tool)",
            "チェックしたキーを押しながら Drag のトリガーを押すと、トリガーにせずボタンをそのまま使います (他のツールの Alt + 右ドラッグなど)";
        "The key that starts scroll mode\nThe keys sent by other software (autofill, macros, key remapping tools) are not triggers",
            "スクロールモードを始めるキーです\n他のソフトが送ったキー (自動入力、マクロ、キー割り当てツールなど) はトリガーになりません";
        "How long the two-button triggers wait for the other button",
            "同時押しのトリガーで、もう一方のボタンを待つ時間です";
        "A trigger released within this time locks scroll mode", "この時間内にトリガーを離すと、スクロールモードに固定します";
        "A move of a Drag trigger up to this is not a drag: it does not scroll, and its release sends a click",
            "Drag のトリガーでこの値以下の移動ではスクロールせず、ボタンを離すとクリックを送ります";
        "Changes the cursor in scroll mode", "スクロールモードのカーソルを変更します";
        "Scrolls horizontally too\nDisable it if you do not use it", "横にもスクロールします\n使わない場合は無効にしてください";
        "Reverses the direction of the vertical scroll", "縦スクロールの方向を逆にします";
        "Reverses the direction of the horizontal scroll", "横スクロールの方向を逆にします";
        "Swaps the vertical and the horizontal scroll", "縦スクロールと横スクロールを入れ替えます";
        "Changes the speed of the vertical scroll", "縦スクロールの速さを変えます";
        "Changes the speed of the horizontal scroll", "横スクロールの速さを変えます";
        "Keeps scrolling after a flick of the ball", "ボールをはじくとスクロールが続きます";
        "The scroll speed and Inertial Scroll are not used while Real Wheel Mode is enabled",
            "リアルホイールモードが有効な場合はスクロール速度と慣性スクロールは使われません";
        "A vertical move up to this does not scroll", "この値以下の縦の移動ではスクロールしません";
        "A horizontal move up to this does not scroll\nToo small, the vertical scroll becomes hard to use",
            "この値以下の横の移動ではスクロールしません\n小さすぎると縦スクロールが使いづらくなります";
        "Accelerates the scroll by the speed of the move, with the multipliers of the table",
            "移動の速さに応じて、テーブルの倍率でスクロールを加速します";
        "The multipliers of the table", "テーブルの倍率です";
        "The table made with Edit... (only when it is valid)", "「編集...」で作成したテーブルです (正しい値の場合だけ選択可能)";
        "Makes the custom table: the multiplier of each threshold of the move",
            "カスタムテーブルを作成します (移動量の閾値ごとの倍率)";
        "Scrolls as a real wheel does, a notch at a time\nThe accel table, the scroll speed and Inertial Scroll are not used",
            "実際のホイールのように一回分ずつスクロールします\nアクセルテーブル、スクロール速度、慣性スクロールは使われません";
        "The wheel value of a notch (a usual mouse sends 120)", "一回分のホイール値です (通常のマウスは 120)";
        "The vertical move made into a notch", "一回分の縦スクロールに変換する移動量です";
        "The horizontal move made into a notch\nUsed when Horizontal Scroll is enabled", "一回分の横スクロールに変換する移動量です\n横スクロールが有効な場合に使われます";
        "Sends the first notch whatever the move (else after half of the move)",
            "移動量に関係なく最初の一回分を送ります (無効の場合は半分の移動量)";
        "Sends a notch at once when the move turns back, whatever the move", "折り返した場合、移動量に関係なく一回分を送ります";
        "Plays a click for each notch of the vertical wheel", "縦ホイールの一回分ごとにクリック音を鳴らします";
        "The volume of the notch sound (the volume mixer of Windows also sets it)",
            "ノッチ音の音量です (Windows の音量ミキサーでも調整できます)";
        "Scrolls in one direction at a time, vertical or horizontal", "縦か横の一方向だけにスクロールします";
        "Fixed: the direction of the larger first move\nSwitching: also switched by a move above the switching threshold",
            "固定: 初回の移動量が多い方向に固定します\n切り替え: さらに切り替え閾値を超える移動で方向を切り替えます";
        "The first direction prefers vertical", "初回の方向の判定で縦を優先します";
        "The first direction is decided by a move above this (smaller moves are ignored)",
            "この値を超える移動で初回の方向を判定します (それ以下は無視)";
        "A move above this switches the direction (Switching)", "この値を超える移動で方向を切り替えます (切り替え)";

        "Trigger", "トリガー";
        // The names of the mouse triggers stay English, as in the Readme and the properties
        // (LRTrigger...): only what is in parentheses is translated
        "LR (Left <<-->> Right)", "LR (左 <<-->> 右)";
        "Left (Left -->> Right)", "Left (左 -->> 右)";
        "Right (Right -->> Left)", "Right (右 -->> 左)";
        "LX1 (Left <<-->> X1)", "LX1 (左 <<-->> X1)";
        "LX2 (Left <<-->> X2)", "LX2 (左 <<-->> X2)";
        "RX1 (Right <<-->> X1)", "RX1 (右 <<-->> X1)";
        "RX2 (Right <<-->> X2)", "RX2 (右 <<-->> X2)";
        "X1", "X1 (拡張1)";
        "X2", "X2 (拡張2)";
        "Send MiddleClick", "中クリック送信";
        "Dragged Lock", "ドラッグ後固定";
        "Install the hooks again after a resume or an unlock", "スリープ復帰とロック解除の後にフックを登録し直す";
        "Helps prevent the triggers from stopping working after them", "復帰後にトリガーが効かなくなる問題を防ぎます";
        "Not with", "無効にするキー";
        
        "Keyboard", "キーボード";
        "Trigger key", "トリガーのキー";
        "VK_CONVERT (Henkan)", "VK_CONVERT (変換)";
        "VK_NONCONVERT (Muhenkan)", "VK_NONCONVERT (無変換)";
        "VK_LWIN (Left Windows)", "VK_LWIN (左 Windows)";
        "VK_RWIN (Right Windows)", "VK_RWIN (右 Windows)";
        "VK_LSHIFT (Left Shift)", "VK_LSHIFT (左 Shift)";
        "VK_RSHIFT (Right Shift)", "VK_RSHIFT (右 Shift)";
        "VK_LCONTROL (Left Ctrl)", "VK_LCONTROL (左 Ctrl)";
        "VK_RCONTROL (Right Ctrl)", "VK_RCONTROL (右 Ctrl)";
        "VK_LMENU (Left Alt)", "VK_LMENU (左 Alt)";
        "VK_RMENU (Right Alt)", "VK_RMENU (右 Alt)";
        
        "Accel Table", "アクセルテーブル";
        "Custom Table", "カスタムテーブル";
        "Edit...", "編集...";
        "A move is multiplied by the multiplier of the nearest threshold", "移動量に最も近い閾値の倍率を、移動量に掛けます";
        "Threshold", "閾値";
        "Multiplier", "倍率";
        "Insert Row", "行を挿入";
        "Delete Row", "行を削除";
        "Copy from:", "コピー元:";
        "Copy", "コピー";
        "The thresholds must be whole numbers", "閾値は整数にしてください";
        "The multipliers must be numbers", "倍率は数値にしてください";
        "Enter at least one row", "1 行以上入力してください";
        "The thresholds must be ascending numbers of 0 or more", "閾値は 0 以上の昇順にしてください";
        "The multipliers must be numbers of 0 or more", "倍率は 0 以上の数にしてください";
        
        "Priority", "プロセス優先度";
        "High", "高";
        "Above Normal", "通常以上";
        "Normal", "通常";
        
        "Simultaneous press time", "同時押し判定時間";
        "Scroll mode lock time", "スクロールモード固定判定時間";
        "Drag threshold", "ドラッグ閾値";
        "Vertical scroll threshold", "縦スクロール閾値";
        "Horizontal scroll threshold", "横スクロール閾値";
        "Vertical scroll speed", "縦スクロール速度";
        "Horizontal scroll speed", "横スクロール速度";

        "Real Wheel Mode", "リアルホイールモード";
        "Wheel delta", "ホイール回転値";
        "Vertical move per notch", "縦ホイール移動値";
        "Horizontal move per notch", "横ホイール移動値";
        "Quick first response", "初回の反応を速くする";
        "Quick turn response", "折り返しの反応を速くする";
        "Notch Sound", "ノッチ音";
        "Sound", "音";
        "Inertial Scroll", "慣性スクロール";
        "Strength", "強さ";
        "Ratchet", "ラチェット";
        "Click", "クリック";
        "Plastic", "プラスチック";
        "Notch sound volume", "ノッチ音の音量";
        
        "VH Adjuster", "縦/横スクロール調整";
        "Fixed", "固定";
        "Switching", "切り替え";
        "Prefer vertical first", "初回縦スクロール優先";
        "First direction threshold", "初回判定閾値";
        "Switching threshold", "切り替え閾値";
        
        "Target Devices", "対象のデバイス";
        "Devices Used for Scrolling", "スクロールに使うデバイス";
        "Mice, trackballs and other pointing devices\nThe buttons of a device turned off are not triggers",
            "マウスやトラックボールなどのデバイスです\nオフのデバイスのボタンはトリガーになりません";
        "In use", "使用中";
        "Not connected", "未接続";
        "Delete the settings of this device?", "このデバイスの設定を削除しますか？";
        "Devices of the same model are shown as one", "同じ機種のデバイスは1つにまとめて表示されます";
        "The devices file could not be read: the devices cannot be changed", "デバイスの設定のファイルを読み込めませんでした (変更できません)";
        "The changes could not be saved to the devices file", "デバイスの設定のファイルに保存できませんでした";

        "Program Settings", "プログラムごとの設定";
        "Settings by Program", "プログラムごとのスクロール設定";
        "The programs that scroll with settings of their own\nJudged by the window under the cursor when the scroll starts",
            "登録したプログラムだけスクロールの設定を変えます\nスクロールを始めたときにカーソル下にあるウィンドウで判定します";
        "Select windows to add", "追加するウィンドウの選択";
        "Select programs to add", "追加するプログラムの選択";
        "Settings of {0}", "{0} の設定";
        "Select one program to change its settings", "設定するプログラムを1つ選んでください";
        "Global setting ({0})", "通常の設定 ({0})";
        "On", "オン";
        "Off", "オフ";
        "Custom", "指定する";
        "Speed", "速度";
        "The program settings file could not be read: changes are not saved", "プログラムごとの設定のファイルを読み込めませんでした (変更は保存されません)";
        "The changes could not be saved to the program settings file", "プログラムごとの設定のファイルに保存できませんでした";

        "Excluded Programs", "除外リスト";
        "Scrolling Disabled", "スクロール無効";
        "Add from Window...", "ウィンドウから追加...";
        "Browse...", "参照...";
        "Remove", "削除";
        "The programs whose windows have scrolling disabled\nJudged by the window under the cursor when a trigger is pressed",
            "スクロールを無効にするプログラムです\nトリガーを押したときにカーソル下にあるウィンドウで判定します";
        "A warning icon: not found (e.g. uninstalled, or updated to another folder)",
            "警告アイコン: 見つからないもの (アンインストール済み、更新で別のフォルダーに移ったものなど)";
        "Select windows to exclude", "除外するウィンドウの選択";
        "Find a setting", "設定の検索";
        "No settings found", "見つかりません";
        "Filter:", "絞り込み:";
        "Window", "ウィンドウ";
        "Program", "プログラム";
        "A program not listed: open its window, then Refresh",
            "一覧にないプログラムは、そのウィンドウを開いてから「更新」を押してください";
        "Refresh", "更新";
        "Select programs to exclude", "除外するプログラムの選択";
        "Programs", "プログラム";
        "These files are not programs (.exe): they were not added", "次のファイルはプログラム (.exe) ではないため、追加しませんでした";
        "... and {0} more", "... ほか {0} 件";
        "The exclusions file could not be read: changes are not saved", "除外リストのファイルを読み込めませんでした (変更は保存されません)";
        "The changes could not be saved to the exclusions file", "除外リストのファイルに保存できませんでした";

        "H-Scroll Compatibility", "横スクロール互換";
        "Horizontal Scroll by Scroll Bar", "スクロールバーで横スクロール";
        "Select windows for H-Scroll Compatibility", "横スクロール互換にするウィンドウの選択";
        "Select programs for H-Scroll Compatibility", "横スクロール互換にするプログラムの選択";
        "The programs that do not scroll horizontally with the horizontal wheel (e.g. Explorer)\nThe horizontal scroll is sent to their scroll bars (WM_HSCROLL)",
            "横ホイールで横スクロールしないプログラムです (エクスプローラーなど)\n横スクロールをスクロールバーの操作 (WM_HSCROLL) として送ります";
        "The H-Scroll Compatibility file could not be read: changes are not saved", "横スクロール互換のファイルを読み込めませんでした (変更は保存されません)";
        "The changes could not be saved to the H-Scroll Compatibility file", "横スクロール互換のファイルに保存できませんでした";

        "Properties", "設定ファイル";
        "Reload", "再読み込み";
        "Open Dir", "フォルダを開く";
        "Add", "追加";
        "Delete", "削除";
        "Default", "デフォルト";
        
        "Cursor Change", "カーソル変更";
        "Horizontal Scroll", "横スクロール";
        "Reverse Vertical Scroll", "縦スクロール反転";
        "Reverse Horizontal Scroll", "横スクロール反転";
        "Swap Scroll (V.H)", "縦/横スクロール入れ替え";
        "Pause", "一時停止";
        
        "Language", "言語";
        
        "About", "バージョン情報";
        "Version", "バージョン";
        "Running as administrator", "管理者として実行";
        "Yes", "はい";
        "No", "いいえ";
        "License", "ライセンス";
        "Libraries", "ライブラリ";
        "Check for updates", "更新を確認";
        "Asks GitHub for the latest version", "GitHub で新しいバージョンを確認します";
        "Checking for updates...", "更新を確認しています...";
        "W10Wheel is up to date", "最新バージョンです";
        "Version {0} is available", "新しいバージョン {0} があります";
        "Could not check for updates", "更新を確認できませんでした";
        "Release page", "リリースのページ";

        "Delete these properties?", "この設定ファイルを削除しますか？";
        "Reset all the settings to their defaults?", "すべての設定を既定値に戻しますか？";
        "The language and the custom table are kept.", "言語とカスタムテーブルの内容は変わりません。";

        "Exit", "終了";
    ] |> Map.ofList

let get_ja msg =
    match JapaneseMessage.TryFind msg with
    | Some ja_msg -> ja_msg
    | None -> msg

// The remap targets that are also names of the triggers (Middle), kept apart from JapaneseMessage:
// the triggers' names stay English (see "Trigger" above)
let private RemapTargetJapanese =
    [
        "Left", "左";
        "Right", "右";
        "Middle", "中";
    ] |> Map.ofList

// A remap target (Remap.targetLabel): its own word first, else as get_ja
let get_remap_target_ja msg =
    match RemapTargetJapanese.TryFind msg with
    | Some ja_msg -> ja_msg
    | None -> get_ja msg

