# Raspberry Pi Pico + MPU-6050 導入ガイド

2026-09-12: [ホットプラグ・HID無効化の更新手順](PICO_HOTPLUG_2026-09-12.md)を追加。boot.pyとcode.pyを更新後、USBを抜き差ししてください。

## 必要なもの

- Raspberry Pi Pico / Pico H / Pico W / Pico WHのいずれか
- GY-521などのMPU-6050搭載モジュール
- メス－メスのジャンパー線4本
- Pico用USBケーブル
- センサーを固定する両面テープまたは面ファスナー

Picoにピンヘッダーがない場合は、ピンヘッダーとはんだ付けが必要になる。Pico H/WHはピンヘッダー実装済み。

## 配線

電源は安全のためPicoの3.3Vを使用する。MPU-6050モジュールをVBUSの5Vへ接続しない。

![Raspberry Pi PicoとMPU-6050の配線図](images/pico-mpu6050-wiring.svg)

| MPU-6050 | Raspberry Pi Pico | Pico物理ピン |
|---|---|---:|
| `VCC` | `3V3(OUT)` | 36 |
| `GND` | `GND` | 38 |
| `SDA` | `GP4 / I2C0 SDA` | 6 |
| `SCL` | `GP5 / I2C0 SCL` | 7 |

`INT`、`AD0`、`XDA`、`XCL`は接続しない。

```text
      MPU-6050                    Raspberry Pi Pico
    ┌───────────┐                ┌─────────────────┐
    │ VCC   ●───┼────────────────┤ 3V3(OUT) pin 36 │
    │ GND   ●───┼────────────────┤ GND      pin 38 │
    │ SDA   ●───┼────────────────┤ GP4      pin  6 │
    │ SCL   ●───┼────────────────┤ GP5      pin  7 │
    └───────────┘                └─────────────────┘
```

## CircuitPythonの導入

1. Picoの`BOOTSEL`ボタンを押しながらPCへUSB接続する。
2. `RPI-RP2`ドライブが表示されたら、使用機種用のCircuitPython UF2ファイルをコピーする。
3. 再起動後に`CIRCUITPY`ドライブが表示されることを確認する。
4. 本リポジトリの`firmware/raspberry-pi-pico/boot.py`と`code.py`を`CIRCUITPY`ドライブ直下へコピーする。
5. Picoを一度抜き差しする。`boot.py`の設定により、Windowsへコンソール用とデータ用の2個のCOMポートが追加される。

CircuitPythonのダウンロード先:

- [Raspberry Pi Pico](https://circuitpython.org/board/raspberry_pi_pico/)
- [Raspberry Pi Pico W](https://circuitpython.org/board/raspberry_pi_pico_w/)

## DisplayRotateの設定

1. DisplayRotateの設定画面を開く。
2. 「自動回転」タブの「接続・動作の詳細を表示」を開く。
3. 「Picoを自動検出」を有効にする。識別パケットがデータ用COMポートを特定する。識別パケットのない旧ファームウェアでは自動検出をオフにし、「ポート更新」から手動選択する。
4. 通信速度は`115200`、安定待ちは`1000 ms`を目安に「接続・動作設定を適用」を押す。USB CDCでは速度値は実質使用されない。
5. 「対象画面の選択・校正」を押し、一覧から画面を選ぶ。「画面を識別」で画面番号を確認できる。
6. 通常の横向きで静止し、次に物理的に右へ90°回して静止する。新しい安定した値を受信したら「次へ」で進み、確認画面の「完了」で保存する。
7. 「自動回転を有効にする」をオンにする。即時に反映・保存される。

校正中は画面を回転しない。センサーが切断されると次へ進めない。キャンセルした場合は以前の設定を保持する。登録モニターが見つからない時は、別の画面へ自動で切り替えない。

実装上、CircuitPythonの接続認識に必要なDTRをPC側で有効にしている。[CircuitPython USB CDCの接続条件](https://docs.circuitpython.org/en/stable/shared-bindings/usb_cdc/#usb_cdc.Serial.connected)

## 取り付け前の確認

両面テープで固定する前に、手でセンサーを画面と平行に持って4方向を確認する。回転方向が逆でも校正ウィザードが補正するため、基板を表裏反転する必要はない。角度表示と受信Hzが継続して更新されることも確認する。

## 異常時

- 角度が表示されない: もう一方のCOMポート、4本の配線、`CIRCUITPY`内のファイル名を確認する。
- Picoが頻繁に再起動する: VCCが3V3(OUT)へ接続されているか、配線の短絡がないか確認する。
- 自動回転しない: 校正・自動回転の有効化を確認し、一時停止や手動優先の残り時間を確認する。安定IDがない旧設定は一度再校正する。
- 動かすとすぐ回転する: 安定待ちを1500～2000msへ増やす。
