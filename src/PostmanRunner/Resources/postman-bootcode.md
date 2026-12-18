# Steps

## 1. Clone
`git clone https://github.com/postmanlabs/postman-sandbox.git`


## 2. Install dependencies and generate the bootcode

`npm ci`

`npm run cache`

This generates the following two files:

```
.cache\
  bootcode.js
  bootcode.browser.js
```

## 3. Extract the browser bootcode
``` powershell
node -e "const load = require('./.cache/bootcode.browser.js'); load((err, code) => { if (err) throw err; if (typeof code !== 'string' || !code.trim()) throw new Error('Invalid bootcode'); require('node:fs').writeFileSync('postman-bootcode.js', code, 'utf8'); console.log('Wrote postman-bootcode.js (' + Buffer.byteLength(code, 'utf8') + ' bytes)'); });"
```