# センサー数値オーバーレイ（WinUI 3版）

## 操作

- `Ctrl + Alt + G` で表示／非表示。長押しのリピートでは切り替わらない。
- 「ショートカット」の「数値表示」で任意のキーに変更し、「ショートカットを適用」で保存する。
- 「自動回転」の「センサー数値を最前面に表示」ボタンからも切り替え可能。
- 起動時は非表示。設定画面を通知領域に閉じても表示を継続し、アプリ終了時に閉じる。

## 表示仕様

表示開始時にマウスがある画面の右上へ、不透明度約82%のパネルを表示する。ライト／ダーク配色に追従し、背後のウィンドウへのクリックを通過させ、キーボードのフォーカスを奪わない。表示中はその画面に留まり、表示構成が変われば作業領域に収め直す。対象画面がなくなればマウスのある画面に移る。

表示するのは **加速度から算出した平面角度（°、小数1桁）**、接続ポート、受信頻度、非表示キー。MPU6050の生の3軸ジャイロ値／角速度ではない。現在のPicoファームは加速度パケットを送信しており、今回ファームの書き換えは不要。表示用の基準角度を引いた値であり、Windowsの画面回転角度とは異なる。

### 表示角度の校正（2026-09-16追加）

1. 数値表示を開き、センサーを基準にしたい姿勢で静止させる。
2. 「自動回転」ページの「現在の姿勢を表示の0°にする」を押す。
3. 現在の有効な角度を `OverlayReferenceAngle` に即時保存し、以降は `(センサー角度 − 基準角度)` を0～359.9°で表示する。再起動後も基準を保持する。

「表示角度の補正を解除」で基準を0に戻す。自動回転用の校正・方向・有効状態は変更しない。接続切れ、750msより古い値、無効値では新たに校正せず以前の基準を保持する。取得した1サンプルを基準とするため、押す前に静止させること。校正ダイアログ／キー編集の進行中は変更を拒否する。

### タスクトレイから終了（2026-09-16追加）

左クリックは設定画面を開く。右クリックは「設定を開く」「終了」メニューを開く。「終了」はウィンドウを非表示にするのではなくアプリを終了し、数値表示・センサー・グローバルキー・トレイアイコンを解放する。編集中のダイアログを閉じ、未適用の編集は保存しない。

更新はWindows側で100ms間隔。有効値が750msを超えて届かない、切断、非数値、未来の時刻の場合、古い数値を残さず「—」にする。ホットプラグによる再接続後は新しい有効値で復帰する。

自動回転オフでも一時的にセンサーを接続するが、自動回転を有効化したり校正設定を書き換えたりしない。非表示時は、自動回転・校正がセンサーを必要としていなければ接続を解放する。接続条件は既存のCOM／自動検出設定に従う。

## キーと異常系

回転4キーと数値表示キーの重複・無効キーを拒否する。キー編集・校正中は5キーを一時解除し、終了後に再登録する。保存・登録失敗時は以前の設定と登録の復元を試み、失敗を画面に通知する。起動時に数値表示キーだけが他アプリと競合しても、回転4キーの登録は維持する。数値表示ボタンは引き続き使用できる。

最前面表示は通常のデスクトップウィンドウに対するもの。UACのセキュアデスクトップ、排他的全画面、他の最前面ウィンドウより常に上に出ることは保証しない。

## 構成

```mermaid
flowchart TD
    Key[WM_HOTKEY ID 5 / MVVMボタン] --> Toggle[DesktopService.ToggleOverlay]
    Toggle --> Lease{自動回転・校正・表示のいずれかが必要?}
    Lease -->|はい| Sensor[SerialOrientationMonitor]
    Lease -->|いいえ| Stop[センサー停止]
    Sensor --> Sample[SensorSnapshot]
    Sample --> Fresh{750ms以内の有効値?}
    Fresh -->|はい| Number[平面角度を数値化]
    Fresh -->|いいえ| Empty[— に置換]
    Number --> Overlay[SensorOverlay / Win32半透明ウィンドウ]
    Empty --> Overlay
```

```mermaid
classDiagram
    MainWindow --> MainViewModel
    MainWindow --> SensorOverlay
    MainViewModel --> DesktopService
    MainViewModel --> ShortcutViewModel
    DesktopService --> AppConfig
    DesktopService --> SerialOrientationMonitor
    SensorOverlay --> SensorOverlayText
    SensorOverlayText --> SensorSnapshot
```

設定UIは引き続きWinUI 3／CommunityToolkit.Mvvm。描画面のみNativeWindowとGDIのWin32レイヤードウィンドウを使用する。`WS_EX_LAYERED`、`WS_EX_TRANSPARENT`、`WS_EX_NOACTIVATE`、`WS_EX_TOOLWINDOW` と `SWP_NOACTIVATE` により、透明・クリック通過・非アクティブ表示を実現する。

参考: [Microsoft: レイヤードウィンドウの透過度](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setlayeredwindowattributes)、[Microsoft: Window Features](https://learn.microsoft.com/en-us/windows/win32/winmsg/window-features)。

## 検証

2026-09-16の追加確認: .NETテスト183項目成功（表示用校正とトレイ終了の17項目を追加）。実ディスプレイ検証4件はアクセス拒否でスキップ。WinUI配布EXEのプレビューで校正UIを描画確認し、終了メニューのクリック処理からプロセスが終了コード0で終了することを確認した。実Picoの姿勢を変えての校正と、Windowsの通知領域からの実際の右クリック操作は未確認。

2026-09-15の確認結果: .NETテスト166項目成功（今回追加35項目を含む）。実ディスプレイ構成の検証4件はアクセス拒否によりスキップしており、成功数に含めない。Picoファーム回帰テスト4項目成功。配布用WinUI EXEのプレビュー統合テスト成功。ライト／ダークの数値表示、古い値の表示、通常幅・狭い幅のキー設定画面を画像で確認済み。

`dotnet run --project tests/DisplayRotate.Tests/DisplayRotate.Tests.csproj -c Release -- --ui-smoke` で、数値の鮮度・異常値、接続の必要条件、設定変更・取消、重複、OS登録失敗時の復元、ネイティブウィンドウの属性・不透明度・フォーカス維持・非表示・破棄を検証する。実機の画面回転やキー入力の注入は行わない。

WinUI配布EXEの `--preview --smoke` でキー編集ダイアログの取消、数値表示の表示／非表示、後片付けと各ページの描画を確認する。プレビューでは実センサー接続、グローバルキー登録、設定保存、自動画面回転は行わない。

Pico実機の抜き差しと表示の追従、実際のキーによる切り替え、異なるDPIの複数画面での見え方は手動確認が必要。
