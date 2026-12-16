import test from 'node:test'
import assert from 'node:assert/strict'
import { format } from './format.js'

test('mixed Chinese dictation', () => {
  const raw = '在git hub用code x调a p i。'
  assert.equal(format(raw,0), '在GitHub用Codex调API。')
  assert.equal(format(raw,1), '在GitHub用Codex调API')
  assert.equal(format(raw,2), raw)
})
test('keep identifiers, punctuation and versions', () => {
  const raw = 'github.com/api api_key C++ v0.2.1 rapid api2？'
  assert.equal(format(raw,1), raw)
})
