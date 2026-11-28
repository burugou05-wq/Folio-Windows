# オンデバイス AI 検索モデルとライセンス情報

Folio for Windows は、すべての画像解析および自然言語セマンティック検索を端末内（ローカル）のみで完結させます。ユーザーのイラストや検索クエリが外部の AI サービスへ送信されることはありません。

## 1. 採用モデル

- **モデルID**: `AUXOUT-TEAM/clip-japanese-base-v2-onnx`
- **ベースモデル**: `line-corporation/clip-japanese-base-v2`（LY Corporation 公開の日本語 CLIP モデル）
- **トークナイザー**: `spiece.model`（`rinna/japanese-roberta-base` 由来 SentencePiece Unigram 語彙 32,000）
- **埋め込み次元**: 256 次元（L2 正規化済み）
- **量子化形式**: `q4f16`（軽量・高速推論、総サイズ約 143 MB）

### 選定理由

- 日本語の自然なイラスト検索（「青い夜空」「透明感のあるイラスト」「淡いピンク色の作品」「暗い雰囲気のイラスト」「モノクロのイラスト」）に加え、英語キーワードおよび `ConceptBridge` 辞書との組み合わせにより高い再現率を実現できます。
- 巨大なマルチモーダル LLM を導入せず、画像側 約 45.4 MB + テキスト側 約 90.2 MB の軽量モデルで高速に動作します。
- ONNX Runtime の **DirectML Execution Provider** により Windows 上の GPU（NVIDIA / AMD / Intel）でハードウェアアクセラレーションが利用でき、非対応環境では自動的に **CPU Execution Provider** へフォールバックします。

## 2. モデルファイル・取得元・SHA-256 ハッシュ値

アプリは起動ディレクトリ配下の `Models\clip-japanese-base-v2-onnx\` または `%LOCALAPPDATA%\Folio\Models\clip-japanese-base-v2-onnx\` を参照します。未導入の場合はメニュー等からオンデマンド取得し、保存前に下記の SHA-256 ハッシュ値を厳密に検証します。

| ファイル名 | 取得元 URL | サイズ (Bytes) | SHA-256 |
| --- | --- | ---: | --- |
| `vision_model_q4f16.onnx` | `https://huggingface.co/AUXOUT-TEAM/clip-japanese-base-v2-onnx/resolve/main/onnx/vision_model_q4f16.onnx` | 47,651,034 | `ef224e6127d6b66e79eab7ec2b4245acfa9ca070f0c66dbb27e93732bf09a76f` |
| `text_model_q4f16.onnx` | `https://huggingface.co/AUXOUT-TEAM/clip-japanese-base-v2-onnx/resolve/main/onnx/text_model_q4f16.onnx` | 94,564,770 | `653d6e3393d4c989cee268a5280fccd96dab1f6a93223e56bcb6cb9757503cb6` |
| `config.json` | `https://huggingface.co/AUXOUT-TEAM/clip-japanese-base-v2-onnx/resolve/main/config.json` | 704 | `7c07e5ca8f43d043a4d994806098387c53e6ae0b130ede9e57e6dc4c4ec62493` |
| `spiece.model` | `https://huggingface.co/line-corporation/clip-japanese-base-v2/resolve/main/spiece.model` | 805,634 | `b5cbdfa8aa7c54c8c5af85b78c309c54a5f2749a20468bf6f60eee007fe6fec1` |

## 3. ライセンス・配布条件

- **モデル本体 (`line-corporation/clip-japanese-base-v2` / `AUXOUT-TEAM/clip-japanese-base-v2-onnx`)**: **Apache License 2.0**（Copyright 2025 LY Corporation / AUXOUT-TEAM による ONNX 変換・量子化）
- **トークナイザー (`rinna/japanese-roberta-base` 由来)**: **MIT License**
- **推論基盤 (`Microsoft.ML.OnnxRuntime.DirectML`, `Microsoft.ML.Tokenizers`)**: **MIT License**

## 4. macOS 版との互換性について

Apple Vision の `VNFeaturePrintObservation` と Windows 側 CLIP 特徴ベクトルには数値互換性がないため、Google Drive の `artwork.json` にはプラットフォーム固有の解析キャッシュを含めません。各端末のローカル SQLite キャッシュ（`%LOCALAPPDATA%\Folio\folio-cache.db`）に保存し、別端末から同期された作品は端末側で自動的にバックグラウンド再解析されます。
