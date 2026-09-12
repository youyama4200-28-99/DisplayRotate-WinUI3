# Picoホットプラグ・自動回転時の入力対策

## 調査

同梱ソースに矢印キー送信用のSendInput / SendKeys / keybd_event / HIDレポート送信はない。自動回転はWindowsの表示APIを直接呼ぶ。ただし旧処理にはSetCursorPosによるポインター補正があり、Picoのboot.pyはHIDを無効化していなかった。

実際に矢印キーが送信されたと確認したわけではない。HIDが列挙されるだけで入力が発生するわけでもない。選択移動の原因は実機・対象アプリでの再現確認が必要。

## 変更

- USB構成変更時に受信値を即時無効化し、読み取りタイムアウト200msを使い旧ポートを解放・再検索。通知がなくても定期再検索する。
- 自動検出ではCOM番号変更に追従。手動COM指定は指定先を保持する。
- 接続IDで回転／校正の安定判定をリセット。高速な抜き差しでも前の接続の静止時間を引き継がない。
- ポート列挙の一時例外から再試行する。有効角度が途切れた接続は無関係なバイトを受信していても再検索する。
- 自動回転ではアプリによるSetCursorPos補正を行わない。手動回転の補正は維持。同じ向きが既に適用済みなら表示設定を再適用しない。
- Picoはusb_hid.disable()でキーボード・マウスとして列挙しない。CDC書き込みタイムアウト0.2秒、再接続時の識別パケット即時送信を追加。

OSや対象アプリ自身が表示サイズ変更に伴いポインター・レイアウト・フォーカスを調整することまでは抑止しない。

## 更新

1. DisplayRotateを終了し、新しいDisplayRotate.WinUI.exeへ交換する。
2. CIRCUITPYのboot.pyとcode.pyを `firmware/raspberry-pi-pico` の更新版で置き換える。
3. **USBを抜いて接続し直す。boot.pyのHID設定はcode.pyの再読込だけでは反映されない。**
4. Pico自動検出を有効にする。HID構成変更でCOM番号が変わった場合、手動接続なら選び直す。
5. 一時停止中に抜き差しし、接続表示の復帰を確認してから再開する。校正設定は保持する。

## テスト

ローカル結果: Windows側131件成功、DisplayConfig検証4件はアクセス制限でスキップ。Pico疑似実行4件成功。

疑似ポートによる未接続起動、後挿し、切断時の値破棄、ハンドル解放、COM番号変更、列挙失敗、連続Start/Stop、接続をまたぐ安定判定を検証。

`python tests/firmware/test_pico.py` は実際のboot.py/code.pyを疑似CircuitPythonモジュールで実行し、HID無効化・再接続時の識別・書き込み失敗の復帰・パケット形式を検証する。

実機への書き込み・物理的抜き差し・実画面回転・矢印様動作の消失は未検証。

## 参考

- [CircuitPython usb_hid](https://docs.circuitpython.org/en/10.0.x/shared-bindings/usb_hid/)
- [CircuitPython usb_cdc](https://docs.circuitpython.org/en/stable/shared-bindings/usb_cdc/)
- [Windows SetCursorPos](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setcursorpos)
