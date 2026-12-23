/**
 * What the public edge itself answers when the gateway or the site behind it is away, asked of a real Caddy with
 * the published Caddyfile and nobody behind it. Skipped without Docker.
 * Run: node --test deploy/tests/caddy-outage.test.mjs
 */
import assert from 'node:assert/strict'
import { execFileSync, spawnSync } from 'node:child_process'
import { readFileSync } from 'node:fs'
import { dirname, join } from 'node:path'
import { after, describe, it } from 'node:test'
import { fileURLToPath } from 'node:url'

const root = join(dirname(fileURLToPath(import.meta.url)), '../..')
const image = readFileSync(join(root, 'docker-compose.public.yml'), 'utf8').match(/image: (caddy:\S+)/)[1]
const docker = (...args) => execFileSync('docker', args, { encoding: 'utf8' }).trim()
const hasDocker = spawnSync('docker', ['info'], { stdio: 'ignore' }).status === 0

describe('Caddy with nobody behind it', { skip: !hasDocker && 'needs Docker' }, () => {
  if (!hasDocker) return
  const container = docker(
    'run', '-d', '--rm', '-e', 'CADDY_SITE=http://:80', '-p', '127.0.0.1::80',
    '-v', `${join(root, 'deploy/Caddyfile.elements-api')}:/etc/caddy/Caddyfile:ro`, image,
  )
  after(() => docker('rm', '-f', container))
  const base = `http://127.0.0.1:${docker('port', container, '80/tcp').split(':').pop()}`

  /** The first request may come before Caddy listens. */
  async function get(path) {
    for (let attempt = 1; ; attempt++) {
      try {
        return await fetch(base + path, { signal: AbortSignal.timeout(10_000) })
      } catch (error) {
        if (attempt === 40) throw error
        await new Promise((resolve) => setTimeout(resolve, 250))
      }
    }
  }

  it('answers an API call with a problem that says when to come back', async () => {
    const response = await get('/api/v1/market/board')
    assert.equal(response.status, 502)
    assert.equal(response.headers.get('retry-after'), '5')
    assert.equal(response.headers.get('cache-control'), 'no-store')
    assert.equal(response.headers.get('content-type'), 'application/problem+json')
    assert.equal(response.headers.get('x-content-type-options'), 'nosniff')
    assert.equal(response.headers.get('server'), null)
    assert.equal(response.headers.get('access-control-allow-origin'), null)
    assert.deepEqual(await response.json(), {
      type: 'about:blank',
      title: 'Bad Gateway',
      status: 502,
      detail: 'The API is not reachable right now. Try again in a few seconds.',
    })
  })

  it('lets a page of any origin read it for the open scientific API', async () => {
    const response = await get('/api/v2/elements/fe')
    assert.equal(response.status, 502)
    assert.equal(response.headers.get('access-control-allow-origin'), '*')
    assert.equal((await response.json()).status, 502)
  })

  it('tells a visitor of the site in Turkish', async () => {
    const response = await get('/')
    assert.equal(response.status, 502)
    assert.equal(response.headers.get('retry-after'), '5')
    assert.match(await response.text(), /Site şu an yanıt vermiyor/)
  })
})
