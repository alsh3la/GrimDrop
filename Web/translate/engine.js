// The translator, in a worker of its own. bergamot-translator-worker.js and .wasm beside this file are Mozilla's and the Bergamot project's,
// unchanged (@browsermt/bergamot-translator 0.4.9, MPL-2.0, https://github.com/browsermt/bergamot-translator).
//   in:  {id, steps: [{pair: "en-ar", url: "https://…/"}], texts: ["…"]}      two steps go through English
//   out: {id, texts} or {id, error}
"use strict";

const loaded = new Map();              // pair -> its model; at most the two that were used last
let program = null;

function start() {
  return program ??= (async () => {
    const wasm = await (await fetch("bergamot-translator-worker.wasm")).arrayBuffer();
    return new Promise((resolve, reject) => {
      self.Module = {
        instantiateWasm(info, accept) {
          // Firefox has its own fast version of these; everywhere else the program uses the ones it brings.
          const own = { int8_prepare_a: "int8PrepareAFallback", int8_prepare_b: "int8PrepareBFallback", int8_prepare_b_from_transposed: "int8PrepareBFromTransposedFallback",
            int8_prepare_b_from_quantized_transposed: "int8PrepareBFromQuantizedTransposedFallback", int8_prepare_bias: "int8PrepareBiasFallback",
            int8_multiply_and_add_bias: "int8MultiplyAndAddBiasFallback", int8_select_columns_of_b: "int8SelectColumnsOfBFallback" };
          const gemm = Object.fromEntries(Object.entries(own).map(([name, mine]) => [name, (...args) => self.Module.asm[mine](...args)]));
          WebAssembly.instantiate(wasm, { ...info, wasm_gemm: gemm }).then((r) => accept(r.instance)).catch(reject);
          return {};
        },
        onRuntimeInitialized() { resolve({ m: self.Module, service: new self.Module.BlockingService({ cacheSize: 0 }) }); },
        onAbort: (why) => reject(new Error(String(why))),
      };
      importScripts("bergamot-translator-worker.js");
    });
  })();
}

const SETTINGS = "beam-size: 1\nnormalize: 1.0\nword-penalty: 0\ncpu-threads: 0\ngemm-precision: int8shiftAlphaAll\nskip-cost: true\nalignment: soft\nquiet: true\nquiet-translation: true\nmax-length-break: 128\nmini-batch-words: 1024\nworkspace: 128\nmax-length-factor: 2.0\n";

async function model(m, { pair, url }, keep) {
  if (loaded.has(pair)) { const same = loaded.get(pair); loaded.delete(pair); loaded.set(pair, same); return same; }
  const read = async (name, align) => {
    const answer = await fetch(url + name);
    if (!answer.ok) throw new Error(`${pair}: ${name} isn't there`);
    const bytes = new Int8Array(await answer.arrayBuffer());
    const memory = new m.AlignedMemory(bytes.byteLength, align);
    memory.getByteArrayView().set(bytes);
    return memory;
  };
  for (const [old, it] of loaded) if (loaded.size >= 2 && !keep.includes(old)) { it.delete(); loaded.delete(old); }
  const [weights, words, vocab] = [await read("model.bin", 256), await read("words.bin", 64), await read("vocab.bin", 64)];
  const vocabs = new m.AlignedMemoryList();
  vocabs.push_back(vocab);
  const made = new m.TranslationModel(SETTINGS, weights, words, vocabs, null);
  loaded.set(pair, made);
  return made;
}

async function translate({ steps, texts }) {
  const { m, service } = await start();
  const models = [];
  for (const step of steps) models.push(await model(m, step, steps.map((s) => s.pair)));
  const input = new m.VectorString(), options = new m.VectorResponseOptions();
  for (const text of texts) { input.push_back(text); options.push_back({ alignment: false, html: false, qualityScores: false }); }
  let answers = null;
  try {
    answers = models.length > 1 ? service.translateViaPivoting(...models, input, options) : service.translate(models[0], input, options);
    return texts.map((_, i) => answers.get(i).getTranslatedText());
  } finally { input.delete(); options.delete(); answers?.delete(); }
}

let last = Promise.resolve();          // one at a time
self.onmessage = ({ data }) => {
  last = last.then(async () => {
    try { postMessage({ id: data.id, texts: await translate(data) }); }
    catch (e) { postMessage({ id: data.id, error: String(e?.message || e) }); }
  });
};
