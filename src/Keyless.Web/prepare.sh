#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
mkdir -p public/runtime public/models/whisper-tiny/onnx
cp node_modules/onnxruntime-web/dist/ort-wasm-simd-threaded.jsep.{mjs,wasm} public/runtime/
revision=5332fcc35e32a33b86612b9a57a89be7906102b1
for file in config.json generation_config.json preprocessor_config.json tokenizer.json tokenizer_config.json onnx/{encoder_model,decoder_model_merged}_quantized.onnx; do
  dest="public/models/whisper-tiny/$file"
  curl -fLsS --retry 3 "https://huggingface.co/Xenova/whisper-tiny/resolve/$revision/$file" -o "$dest.tmp"
  mv "$dest.tmp" "$dest"
done
sha256sum -c whisper.sha256
mkdir -p public/licenses
cp node_modules/@huggingface/transformers/LICENSE public/licenses/Transformers.txt
cp node_modules/@huggingface/jinja/LICENSE public/licenses/Jinja.txt
cp ../../licenses/ONNX-Runtime*.txt public/licenses/
