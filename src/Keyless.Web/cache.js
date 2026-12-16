import { cpSync, unlinkSync, readdirSync, readFileSync, writeFileSync } from 'node:fs'
import { createHash } from 'node:crypto'
cpSync('static', 'dist', {recursive:true})
// The backend uses the fixed /runtime/ path, not the duplicate emitted by Vite.
for (const file of readdirSync('dist/assets')) {
  if (/^ort-wasm-simd-threaded\.jsep-.*\.wasm$/.test(file)) unlinkSync('dist/assets/' + file)
}
const files = readdirSync('dist', {recursive:true, withFileTypes:true})
  .filter(f => f.isFile()).map(f => f.parentPath.slice(4).replaceAll('\\','/') + '/' + f.name)
if (!files.some(f => f.endsWith('encoder_model_quantized.onnx'))) throw Error('Run bash prepare.sh first')
const hash = createHash('sha256')
for (const file of files) hash.update(file).update(readFileSync('dist' + file))
const name = 'keyless-' + hash.digest('hex').slice(0,16)
writeFileSync('dist/sw.js', `const name = '${name}'
const files = ${JSON.stringify(files)}
self.addEventListener('install', e => e.waitUntil(caches.open(name).then(c => c.addAll(files))))
self.addEventListener('activate', e => e.waitUntil((async () => {
  for (const k of await caches.keys()) if (k.startsWith('keyless-') && k !== name) await caches.delete(k)
  await clients.claim()
})()))
self.addEventListener('fetch', e => {
  const url = new URL(e.request.url)
  const path = url.pathname === '/' ? '/index.html' : url.pathname
  if (url.origin === location.origin && files.includes(path) && e.request.method === 'GET')
    e.respondWith(caches.open(name).then(async c => (await c.match(path)) || fetch(e.request)))
})
`)
