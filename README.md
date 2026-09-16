# DisplayRotate

<p align="center">
  <img src="assets/DisplayRotate.png" width="160" alt="DisplayRotate icon">
</p>

Windows 11で、グローバルショートカットからディスプレイを回転する軽量な通知領域アプリです。NVIDIA GPUを主対象にしていますが、NVIDIA固有SDKではなくWindows標準APIを利用しています。

## WinUI 3版（2026-09-10）

2026-09-15: [センサー数値の半透明・最前面表示](docs/SENSOR_OVERLAY.md)を追加。初期キーは `Ctrl + Alt + G`、任意に変更可能です。自動回転オフでも使用でき、今回の変更にPicoファーム更新は不要です。

2026-09-12: [Picoホットプラグ・自動回転時の入力対策](docs/PICO_HOTPLUG_2026-09-12.md)。更新時はWindows側EXEに加えてPicoのboot.py/code.pyも交換し、USBを挿し直してください。

新UIは `src/DisplayRotate.WinUI` です。**WinUI 3 + CommunityToolkit.Mvvm** を使用し、Windowsのアプリ用ライト／ダーク設定、アクセントカラー、コントラストテーマの標準リソースに追従します。

- 配布用ファイル: `DisplayRotate.WinUI.exe`（Windows App SDK / .NET同梱）
- ビルド: `powershell -ExecutionPolicy Bypass -File scripts/build-winui.ps1`
- 通知領域の左クリックで操作画面を開き、右クリックで「設定を開く／終了」メニューを表示します。
- 数値表示は「自動回転」ページの「現在の姿勢を表示の0°にする」で校正できます。表示用の基準は自動回転の校正と独立して保存します。
- ×は通知領域へ格納、画面内の「終了」で終了します。
- 旧版と同じ `%APPDATA%\DisplayRotate\settings.json` を読み書きします。旧版を終了してから新しいEXEを起動してください。
- 自動起動を旧EXEで登録済みの場合、新版の「一般」で一度オフ→オンにすると起動先が新EXEへ更新されます。
- 旧WinForms版とそのビルド手順は回帰比較用に残しています。以下の「タブ」「右クリックメニュー」は旧版の操作説明です。

構成図・仕様・検証範囲は [WinUI 3移行資料](docs/WINUI3_MIGRATION.md) を参照してください。GitHub上の既存Releaseが自動的に更新されるわけではありません。

## 特長

- `Alt + 矢印`ですぐに画面を回転
- 4方向のショートカットを自由に変更可能
- トレイの左クリックで対象画面を選び、ボタンから4方向へ回転
- キー記録モードと競合箇所の表示、Escで編集を取消
- マウスポインターがあるディスプレイを自動選択
- マルチディスプレイ対応
- Raspberry Pi Pico / WitMotionセンサーによる物理回転への自動追従（任意）
- PicoのCOMポート自動検出、切断時の自動再接続
- 自動回転の一時停止と、手動回転後の誤上書き防止
- NVIDIAドライバー向けの適用後検証と1回限定の再試行
- Windowsログオン時の自動起動
- 通知領域に常駐
- 管理者権限不要
- 外部通信・テレメトリなし
- .NETランタイムを同梱した単体EXEとして配布可能

## 既定ショートカット

| 向き | ショートカット |
|---|---|
| 0°（横） | `Alt + ↑` |
| 90°（縦） | `Alt + ←` |
| 180°（横・反転） | `Alt + ↓` |
| 270°（縦・反転） | `Alt + →` |

ショートカット実行時に、マウスポインターがあるディスプレイを回転します。通知領域アイコンの左クリックでクイック操作、右クリックの「設定を開く」で設定画面を開きます。クイック操作のボタンは、ポインター位置ではなく一覧で選んだ画面を回転します。

キーを変更するには「ショートカット」タブの「変更」から記録または一覧選択し、最後に「ショートカットを適用」を押します。記録画面が開いている間は回転キーを停止します。

## ダウンロード

GitHubの[Releases](../../releases)から最新の`DisplayRotate.exe`をダウンロードしてください。初回起動時にWindows SmartScreenが表示される場合があります。ソースコードから自分でビルドすることもできます。

> 現在、実行ファイルにはコード署名を付与していません。配布元とハッシュを確認して使用してください。

## 必要環境

- Windows 11 x64
- Windowsで画面回転が有効なGPUおよびディスプレイドライバー
- NVIDIA GPU推奨

自動回転を使う場合は、`Raspberry Pi Pico + MPU-6050`または`WT61PC（TTL）+ USB-TTL変換ケーブル`を追加します。センサーなしでも、従来どおりショートカット機能はすべて利用できます。

## USBセンサー自動回転

1. センサーをディスプレイ背面へ、画面と平行になるよう固定します。
2. 「自動回転」タブの「接続・動作の詳細を表示」を開きます。Pico用ファームウェアでは自動検出を選び、WitMotionや旧ファームウェアでは自動検出をオフにしてCOMポートを選択します。
3. 通信速度`115200`、安定待ち`1000 ms`を目安に「接続・動作設定を適用」を押します。
4. 「対象画面の選択・校正」を開き、一覧で対象を選びます。「画面を識別」で実画面の番号を確認できます。
5. 通常の横向きで静止し、次に物理的に右へ90°回して静止します。安定した新しい値を受信すると「次へ」が有効になります。最後に結果を確認して「完了」を押します。
6. 「自動回転を有効にする」をオンにします。この項目と一時停止は即時に反映・保存されます。

通知領域メニューまたは設定画面から自動回転だけを一時停止できます。手動回転が成功した後は既定30秒間待機し、残り時間を表示します。「今すぐ自動回転に戻す」で待機を解除できます。再開時は新しい姿勢の安定を待ちます。詳細の「スリープ・表示構成変更後にセンサーの向きへ戻す」は必要な場合だけ有効にしてください。

校正中は手動・自動の回転を停止します。登録モニターが不在なら別の画面へ自動的に切り替えません。安定IDがない旧設定を使っている場合は、更新後に一度「対象画面の選択・校正」を実施してください。

機種の選び方、購入先、取り付け、トラブル対処は[USBセンサー導入ガイド](docs/USB_SENSOR_GUIDE.md)を参照してください。

手元のRaspberry Pi Picoを使う場合は、[Pico + MPU-6050導入ガイド](docs/RASPBERRY_PI_PICO_SENSOR.md)に配線、CircuitPython、ファームウェアの導入手順があります。

## ソースから実行

.NET 8 SDKをインストールし、リポジトリのルートで実行します。

```powershell
dotnet run --project src/DisplayRotate/DisplayRotate.csproj
```

## テスト

```powershell
dotnet run --project tests/DisplayRotate.Tests/DisplayRotate.Tests.csproj -c Release
```

テストには純粋なロジックテストに加え、現在のWindowsディスプレイ構成を読み取る診断が含まれます。画面の向きは実際には変更しません。

UIの操作経路・描画を検査する場合は以下を実行します。ユーザー設定や表示方向を変更せず、テスト専用フォームを画面外に生成します。プレビューは`artifacts/ui-smoke/`に出力します。

```powershell
dotnet run --project tests/DisplayRotate.Tests/DisplayRotate.Tests.csproj -c Release -- --ui-smoke
```

## 単体EXEの作成

```powershell
dotnet publish src/DisplayRotate/DisplayRotate.csproj `
  -c Release `
  -r win-x64 `
  --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -p:DebugType=None `
  -o artifacts/publish
```

完成したファイルは`artifacts/publish/DisplayRotate.exe`です。

テストから公開用ビルドまでまとめて実行する場合は、次のスクリプトを利用できます。

```powershell
.\scripts\build-release.ps1
```

`v1.0.0`のようなタグをGitHubへpushすると、GitHub ActionsがEXEとSHA-256ファイルを生成し、GitHub Releaseを自動作成します。

## 設定ファイル

設定は次の場所に保存されます。

```text
%APPDATA%\DisplayRotate\settings.json
```

設定が壊れている場合は、既定値を使用して安全に起動します。

## ドキュメント

- [仕様書](docs/SPECIFICATION.md)
- [アーキテクチャ、フロー図、クラス図](docs/ARCHITECTURE.md)
- [UIレビューへの対応内容・残事項](docs/UI_IMPLEMENTATION_2026-09-10.md)
- [USBセンサー導入・購入ガイド](docs/USB_SENSOR_GUIDE.md)
- [Raspberry Pi Pico + MPU-6050導入ガイド](docs/RASPBERRY_PI_PICO_SENSOR.md)
- [コントリビューションガイド](CONTRIBUTING.md)
- [セキュリティポリシー](SECURITY.md)

## トラブルシューティング

回転できない場合は、Windowsの「設定 → システム → ディスプレイ」で対象画面の向きを手動変更できるか確認してください。機種やドライバーによっては画面回転が無効化されています。

ショートカットが反応しない場合は、他のアプリが同じキーを使用している可能性があります。通知領域から設定を開き、別の組み合わせへ変更してください。

## ライセンス

[MIT License](LICENSE)
