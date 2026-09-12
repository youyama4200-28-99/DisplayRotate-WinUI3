# WinUI 3 / MVVM移行

更新: 2026-09-10

## 実装

| 項目 | 内容 |
|---|---|
| UI | WinUI 3 / Microsoft.WindowsAppSDK 1.8.260710003 |
| MVVM | CommunityToolkit.Mvvm 8.4.2、ObservableObject / RelayCommand / AsyncRelayCommand |
| 対象 | Windows 11 x64、.NET 8 |
| 配布 | 非MSIX・自己完結型 `DisplayRotate.WinUI.exe`。初回起動時に同梱資源を一時ディレクトリへ展開 |
| 設定互換 | 既存の `%APPDATA%\DisplayRotate\settings.json` と同じ形式・原子的保存 |
| 色 | Windowsアプリ用ライト／ダーク設定、システムアクセント、WinUI標準コントラスト資源 |
| 実行中の色変更 | UISettings.ColorValuesChanged + WM_SETTINGCHANGE / WM_THEMECHANGED / WM_DWMCOLORIZATIONCOLORCHANGEDをUIスレッドへ通知 |
| タイトルバー | DWMのダーク属性を同時更新 |
| 常駐 | 非表示NativeWindowでメッセージ受信、NotifyIconで通知領域へ表示 |

表示される通常画面・校正・キー編集・画面識別はWinUI 3で実装。Windows Forms参照はNativeWindow / NotifyIconと既存Keys定義の互換用であり、旧MainFormは新EXEから起動しない。

配色はThemeResourceを使用し、独自のアクセント色やエラー色を固定しない。InfoBarはエラー／成功の意味に応じて標準スタイルを使用する。OS設定は読み取るだけで変更しない。

## 構成図

```mermaid
flowchart LR
    UI[WinUI 3 MainWindow / ContentDialog] <-->|Binding / Command| VM[MainViewModel / ShortcutViewModel]
    UI <-->|進行表示| CVM[CalibrationViewModel]
    VM --> S[DesktopService]
    CVM -->|確定時のみ保存| S
    S --> Store[SettingsSession / AppConfig]
    S --> Auto[AutoRotationController]
    Pico[Pico / WitMotion] --> Serial[SerialOrientationMonitor]
    Serial --> Sample[SensorSnapshot]
    Sample --> S
    Sample --> CVM
    Auto --> Rotation[DisplayRotation / DisplayConfigRotation]
    S --> Rotation
    Win32[トレイ / ホットキー / 表示変更] --> S
    Windows[Windowsの配色設定] --> Theme[UISettings / Win32通知]
    Theme --> UI
```

## クラス図

```mermaid
classDiagram
    ObservableObject <|-- MainViewModel
    ObservableObject <|-- ShortcutViewModel
    ObservableObject <|-- CalibrationViewModel
    MainWindow --> MainViewModel : DataContext
    MainWindow --> CalibrationViewModel : 校正ダイアログ
    MainViewModel *-- ShortcutViewModel : 4方向の編集ドラフト
    MainViewModel --> DesktopService : 操作コマンド
    CalibrationViewModel --> StableSampleWindow : 新鮮な安定サンプル
    DesktopService *-- SettingsSession
    DesktopService *-- SerialOrientationMonitor
    DesktopService *-- AutoRotationController
    DesktopService --> DisplayIdentityResolver
    DesktopService --> DisplayRotation
    class MainViewModel {
        SelectedMonitor
        AutoEnabled
        Status
        Notice
        RotateCommand
        ApplySensorCommand
        ApplyKeysCommand
    }
    class CalibrationViewModel {
        Selected
        Instruction
        Progress
        NextCommand
        Completed
    }
    class DesktopService {
        Tick()
        BeginInteraction()
        SaveCalibration()
        ApplyKeys()
        Dispose()
    }
```

## 操作と安全性

- 左ナビゲーション: 画面を回転 / 自動回転 / ショートカット / 一般。
- 通知領域の左右クリックは操作画面を表示。旧版の右クリックメニューは使用しない。
- ×は非表示、終了ボタンでセンサー・ホットキー・通知領域資源を解放する。
- 手動回転は明示選択した画面だけに適用。切断時は無選択となり、別の画面へ自動的に乗り換えない。同じ安定IDの再接続で選択を復元する。
- グローバルショートカットは従来どおりポインターがある画面に適用する。
- 校正・キー編集中は自動回転とグローバルキーを停止し、キャンセル・完了のどちらでも停止スコープを解放する。
- 校正は4段階。新鮮な連続サンプルで静止を判定し、確認後にID・基準角・方向をまとめて保存する。保存時にも接続IDを再確認する。
- 即時設定と接続／キードラフトを分離。空欄、非有限値、小数、範囲外、キー重複は保存しない。キー登録失敗時は以前の登録を試み、復元にも失敗した場合はその旨を通知する。
- 保存エラーはInfoBarへ残し、センサー更新では消さない。

## ソースの共有

新プロジェクトは既存の `Program.cs`（エントリポイントを除く）、`InteractionState.cs`、`SensorAutoRotation.cs` をリンクしてコンパイルする。`DISPLAYROTATE_CORE` は旧Program.Mainだけを除外する。回転APIやパーサーのコピーを別々に管理しない。

旧 `src/DisplayRotate` は回帰比較・ロールバック用として保持。新旧は同じ単一起動Mutexを使い、通常起動では同時常駐しない。

## ビルドと検証

Windows SDK 10.0.19041以上、.NET SDKを備えたWindows環境で実行する。今回のビルド環境は.NET SDK 9.0.318。初回はNuGetへの接続が必要。

```powershell
powershell -ExecutionPolicy Bypass -File scripts/build-winui.ps1
dotnet run --project tests/DisplayRotate.Tests/DisplayRotate.Tests.csproj -c Release -- --ui-smoke
./artifacts/publish-winui/DisplayRotate.WinUI.exe --preview --smoke
```

出力: `artifacts/publish-winui/DisplayRotate.WinUI.exe`。

`--preview` は設定保存・シリアル接続・グローバルキー登録・実回転を無効化する。モニター一覧とCOMポート一覧の読み取りは行う。`--smoke` を併用するとライト／ダーク各4ページ、詳細欄、狭い幅、キー／校正ダイアログを描画し、キャンセル後の設定維持と操作停止の解放を検証して終了する。モニター未検出時は校正ダイアログ検証を省略する。

描画結果: `artifacts/winui-smoke/*.png`、検証結果: `result.txt`。起動例外は通常 `%LOCALAPPDATA%\DisplayRotate\startup.log`、プレビューでは描画結果と同じディレクトリに記録する。ログに外部送信はない。

## 検証範囲

最終回帰テスト: **120件成功**（既存WinForms UIスモーク16件を含む）。この環境ではDisplayConfigの検証のみを行う4方向のチェックも成功。これとは別に、配布用WinUI EXEのプレビュースモークが成功し、13枚の画面画像を生成した。

- 既存回転ロジック、センサーパーサー、校正安定判定、設定分離・保存失敗のテストを継続。
- MVVMのコマンド有効状態、即時保存とドラフト分離、NaN・無限大・小数・範囲外・未設定ポート・キー重複、モニター切断／再接続、校正の確定保存を追加検証。
- 自己完結型の配布EXEでライト／ダーク描画とダイアログキャンセルを確認。
- 実際の画面回転、Pico実機、OS配色の実切替、高コントラスト実機、Narrator、複数DPIの実機操作、他アプリとのホットキー競合は未確認。プレビュー成功をこれらの実機保証とはしない。

## 公式資料

- [WinUI 3](https://learn.microsoft.com/en-us/windows/apps/winui/winui3/)
- [非パッケージ配布と単一EXE](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/unpackage-winui-app)
- [MVVM Toolkit](https://learn.microsoft.com/en-us/dotnet/communitytoolkit/mvvm/)
