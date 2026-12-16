export function format(raw, mode) {
  if (mode === 2) return raw
  const text = raw.replace(/(?<![\w./@-])(git ?hub|code ?x|a ?p ?i)(?![\w/@-]|\.\w)/gi,
    term => ({github:'GitHub', codex:'Codex', api:'API'})[term.toLowerCase().replaceAll(' ','')])
  return mode === 1 ? text.replace(/。$/, '') : text
}
