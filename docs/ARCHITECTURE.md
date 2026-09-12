# DisplayRotate アーキテクチャ

## WinUI 3版

`src/DisplayRotate.WinUI` の構成・クラス図は [WINUI3_MIGRATION.md](WINUI3_MIGRATION.md) に記載しています。表示UIはWinUI 3、状態通知とコマンドはCommunityToolkit.Mvvm、常駐処理はDesktopServiceへ分離しました。以下は比較用に保持する旧WinForms版の構成です。

## コンポーネント構成

```mermaid
flowchart LR
    User["ユーザー"] --> Main["MainForm"]
    Main --> Quick["QuickRotationForm"]
    Main --> Wizard["CalibrationWizard"]
    Main --> Keys["HotkeyEditorDialog"]
    Main --> Settings["SettingsSession"]
    Settings --> Config["AppConfig / JSON"]
    Sensor["Pico / WitMotion"] --> Serial["SerialOrientationMonitor"]
    Serial --> Parser["WitMotionPacketParser"]
    Parser --> Snapshot["SensorSnapshot"]
    Snapshot --> Main
    Snapshot --> Wizard
    Main --> Controller["AutoRotationController"]
    Controller --> Gate["AutoRotationGate"]
    Controller --> Detector["OrientationDetector"]
    Main --> Identity["DisplayIdentityResolver"]
    Main --> Rotation["DisplayRotation"]
    Rotation --> Modern["DisplayConfigRotation"]
    Rotation --> Legacy["ChangeDisplaySettingsEx"]
```

センサー監視はバックグラウンドで通信し、不変のスナップショットを公開する。MainFormの100msタイマーが最新値を取得し、状態判定・表示・回転適用をUIスレッドで調整する。監視の開始／停止は世代で区別し、停止前の値が新しい接続状態へ混入しないようにする。

## 起動と常駐

```mermaid
flowchart TD
    Start["起動"] --> Mutex{"単一起動Mutex"}
    Mutex -->|"取得できない"| Exit["起動済みを表示して終了"]
    Mutex -->|"取得"| Load["設定読込 / 無効なら既定値"]
    Load --> UI["設定画面・通知領域を構築"]
    UI --> Register["ホットキー登録"]
    Register --> Sensor["設定に従いセンサー監視開始"]
    Sensor --> First{"初回か"}
    First -->|"はい"| Settings["設定画面"]
    First -->|"いいえ"| Tray["通知領域に格納"]
    Tray -->|"左クリック"| Quick["クイック操作"]
    Quick -->|"設定"| Settings
    Tray -->|"右クリック: 設定"| Settings
```

## 対象の決定と回転適用

```mermaid
flowchart TD
    Hotkey["ショートカット"] --> Cursor["ポインターのある画面"]
    Button["クイック操作の方向ボタン"] --> Selected["一覧で選択した画面"]
    Sensor["自動回転"] --> Saved["校正した安定ID"]
    Selected --> Resolve{"安定IDが現在も存在するか"}
    Saved --> Resolve
    Resolve -->|"不在"| Notice["回転せず再選択を案内"]
    Resolve -->|"存在"| Rotate["DisplayRotation"]
    Cursor --> Rotate
    Rotate --> Validate["DisplayConfigで検証"]
    Validate --> Apply["モード再列挙フラグ付きで適用"]
    Apply --> Verify{"実方向が一致するか"}
    Verify -->|"はい"| Restore["カーソル位置を復元"]
    Verify -->|"いいえ"| Retry["最大1回再試行"]
    Retry --> Result{"成功か"}
    Result -->|"はい"| Restore
    Result -->|"いいえ"| Legacy["従来APIを検査・適用"]
    Validate -->|"失敗"| Legacy
    Legacy --> End["結果を返し、成功ならカーソル位置を復元"]
```

安定IDを保存済みの場合、見つからないIDを古いGDI番号で置き換えない。安定IDがない旧自動回転設定は校正を案内する。校正・キー編集の間は回転を抑制する。

## 自動回転の状態判定

```mermaid
flowchart TD
    Tick["最新スナップショット"] --> Blocked{"無効 / 停止 / 手動優先 / 編集中 / 対象不在か"}
    Blocked -->|"はい"| Reset["判定をリセットし待機"]
    Blocked -->|"いいえ"| Fresh{"750ms以内の新しい有効値か"}
    Fresh -->|"いいえ"| Reset
    Fresh -->|"はい"| Stable{"直角付近で設定時間安定したか"}
    Stable -->|"いいえ"| Wait["次のサンプルを待つ"]
    Stable -->|"はい"| Applied{"同じ姿勢を適用成功済みか"}
    Applied -->|"はい"| Wait
    Applied -->|"いいえ"| Retry{"失敗後の5秒待機が終了したか"}
    Retry -->|"いいえ"| Wait
    Retry -->|"はい"| Apply["対象IDを再確認して回転"]
    Apply --> Ack["成功した姿勢を記録 / 失敗なら再試行時刻を設定"]
```

停止中に検出した姿勢を「適用済み」と扱わない。解除・クールダウン終了後は新しい複数の値で判定し直すため、同じ姿勢のままでも再開できる。スリープ等の復帰時復元は任意設定で、直前の自アプリによる表示変更は除外する。

## 保存と取消

```mermaid
flowchart TD
    Draft["キー / 接続の編集用データ"] --> Apply["各項目の適用ボタン"]
    Runtime["有効化 / 一時停止"] --> Commit["保存済み設定をコピー"]
    Apply --> Commit
    Wizard["校正結果の完了"] --> Commit
    Commit --> Edit["対象項目だけ変更"]
    Edit --> Persist["JSON一時ファイルから置換"]
    Persist -->|"成功"| Current["有効設定を更新し動作へ反映"]
    Persist -->|"失敗"| Keep["以前の有効設定を保持し通知"]
```

ショートカットの適用では新しいキー登録を検証し、保存・登録のどちらかが失敗したら旧キー登録へ戻す。自動起動は専用の即時操作としてレジストリに設定する。接続通知は編集内容や設定全体を保存しない。

## 校正フロー

```mermaid
flowchart LR
    Select["画面一覧から選択・識別"] --> Landscape["横向きで安定"]
    Landscape --> Turn["右へ90度回して安定"]
    Turn --> Confirm["対象と補正方向を確認"]
    Confirm --> Check{"同じ画面が接続中か"}
    Check -->|"はい"| Save["完了: 設定を一括保存"]
    Check -->|"いいえ"| Cancel["保存せず案内"]
    Select -->|"取消"| Cancel
    Landscape -->|"取消"| Cancel
    Turn -->|"取消"| Cancel
    Confirm -->|"取消"| Cancel
```

StableSampleWindowは新しい複数サンプル、鮮度、変動幅、サンプル間隔を確認する。時計だけが進んでも同じ値の再読込だけでは安定にならない。

## クラス図

```mermaid
classDiagram
    class MainForm {
        -SettingsSession settings
        -AutoRotationController rotation
        -SerialOrientationMonitor sensor
        -TickState()
        -Calibrate()
        -ApplyKeys()
        -ApplySensorDraft()
    }
    class AutoRotationController {
        +Gate AutoRotationGate
        +Evaluate() int?
        +Acknowledge()
        +ManualRotation()
        +ResumeNow()
        +Reset()
    }
    class SerialOrientationMonitor {
        +Snapshot SensorSnapshot
        +Start(string, int, bool)
        +Stop()
    }
    class SensorSnapshot {
        +Angle double?
        +ReceivedUtc DateTime?
        +Sequence long
        +Port string
        +IsFresh(DateTime) bool
    }
    class SettingsSession {
        +Current AppConfig
        +TryUpdate() bool
    }
    class StableSampleWindow {
        +Observe()
        +Ready(DateTime) bool
        +Reset(DateTime)
    }
    MainForm --> SettingsSession
    SettingsSession --> AppConfig
    MainForm --> SerialOrientationMonitor
    SerialOrientationMonitor --> WitMotionPacketParser
    SerialOrientationMonitor --> SensorSnapshot
    MainForm --> AutoRotationController
    AutoRotationController --> AutoRotationGate
    AutoRotationController --> OrientationDetector
    MainForm --> QuickRotationForm
    MainForm --> CalibrationWizard
    CalibrationWizard --> StableSampleWindow
    CalibrationWizard --> CalibrationResult
    MainForm --> HotkeyEditorDialog
    HotkeyEditorDialog --> HotkeyEditSession
    MainForm --> NoticeState
    MainForm --> DisplayIdentityResolver
    MainForm --> DisplayRotation
    DisplayRotation --> DisplayConfigRotation
    DisplayConfigRotation --> Native
```

## ソース配置

| ファイル | 責務 |
|---|---|
| src/DisplayRotate/Program.cs | 起動、設定データ、回転API、モニターIDとネイティブ定義 |
| src/DisplayRotate/MainForm.cs | 設定・通知領域・UI状態と実行の調整 |
| src/DisplayRotate/InteractionForms.cs | クイック操作、校正、キー記録、画面識別 |
| src/DisplayRotate/InteractionState.cs | 保存セッション、鮮度・安定判定、自動回転制御、通知 |
| src/DisplayRotate/SensorAutoRotation.cs | パケット解析、姿勢分類、ポート探索・監視 |
| tests/DisplayRotate.Tests/Program.cs | 基礎ロジックとディスプレイ診断 |
| tests/DisplayRotate.Tests/InteractionTests.cs | 状態遷移・保存失敗・ID照合の回帰テスト |
| tests/DisplayRotate.Tests/UiSmokeTests.cs | テスト用フォームの操作経路・描画 |
| firmware/raspberry-pi-pico/ | CircuitPythonのUSB CDC設定とMPU-6050読取 |

実装経緯と未検証の実機項目は[UI対応記録](UI_IMPLEMENTATION_2026-09-10.md)を参照。
