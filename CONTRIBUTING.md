# Contributing

DisplayRotateへのIssueやPull Requestを歓迎します。

## 不具合報告

不具合報告には、可能な範囲で次の情報を含めてください。

- Windowsのバージョン
- GPUとドライバーのバージョン
- ディスプレイの台数と接続方式
- 再現手順
- 期待した結果と実際の結果
- 表示されたエラーメッセージ

## 開発手順

1. リポジトリをフォークします。
2. 作業ブランチを作成します。
3. 変更を実装します。
4. `dotnet build -c Release`を実行します。
5. `dotnet run --project tests/DisplayRotate.Tests/DisplayRotate.Tests.csproj -c Release`を実行します。
6. Pull Requestを作成します。

画面回転API周辺を変更する場合は、単一ディスプレイと複数ディスプレイの両方を考慮してください。実画面を回転する自動テストは追加せず、検証専用APIを使用してください。
