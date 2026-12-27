import { defineStore } from 'pinia'
import { computed, ref } from 'vue'

interface TenantChoice { tenantId: string; displayName: string; role: string }
interface Session { token?: string; expiresAt?: number; subject?: string }
const storageKey = 'nexusflow.session'
const pkceKey = 'nexusflow.pkce'
const devEnabled = import.meta.env.DEV && import.meta.env.VITE_AUTH_MODE === 'development'

function base64url(bytes: Uint8Array): string {
  return btoa(Array.from(bytes, b => String.fromCharCode(b)).join(''))
    .replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '')
}

function entraConfig() {
  const clientId = import.meta.env.VITE_ENTRA_CLIENT_ID as string | undefined
  const scope = import.meta.env.VITE_ENTRA_API_SCOPE as string | undefined
  const tenant = (import.meta.env.VITE_ENTRA_TENANT_ID as string | undefined) || 'organizations'
  if (!clientId || !scope || !/^(organizations|[a-zA-Z0-9.-]+)$/.test(tenant))
    throw new Error('Configura VITE_ENTRA_CLIENT_ID, VITE_ENTRA_API_SCOPE y el tenant de Entra.')
  return { clientId, scope, authority: 'https://login.microsoftonline.com/' + tenant + '/oauth2/v2.0',
    redirectUri: window.location.origin + '/' }
}

export const useSessionStore = defineStore('session', () => {
  const session = ref<Session>({})
  const tenants = ref<TenantChoice[]>([])
  const tenantId = ref('')
  const error = ref('')
  const busy = ref(false)
  const devSubject = ref('')
  const isDevelopment = devEnabled
  const signedIn = computed(() => Boolean((devEnabled && session.value.subject)
    || (session.value.token && (session.value.expiresAt ?? 0) > Date.now())))
  const role = computed(() => tenants.value.find(t => t.tenantId === tenantId.value)?.role)

  function persist(value: Session) {
    session.value = value
    sessionStorage.setItem(storageKey, JSON.stringify(value))
  }

  function headers(): Record<string, string> {
    if (!signedIn.value || (!devEnabled && (session.value.expiresAt ?? 0) <= Date.now())
      || (session.value.token && (session.value.expiresAt ?? 0) <= Date.now()))
      throw new Error('Inicia sesión de nuevo para continuar.')
    const result: Record<string, string> = {}
    if (devEnabled && session.value.subject) result['X-Development-Subject'] = session.value.subject
    else if (session.value.token) result.Authorization = 'Bearer ' + session.value.token
    if (tenantId.value) result['X-Tenant-Id'] = tenantId.value
    return result
  }

  async function loadTenants() {
    const response = await fetch('/api/tenants', { headers: headers() })
    if (!response.ok) throw new Error('No se pudieron cargar los tenants (' + response.status + ').')
    tenants.value = await response.json() as TenantChoice[]
    if (!tenants.value.some(t => t.tenantId === tenantId.value))
      tenantId.value = tenants.value[0]?.tenantId ?? ''
  }

  async function login() {
    error.value = ''
    try {
      const config = entraConfig()
      const verifier = base64url(crypto.getRandomValues(new Uint8Array(32)))
      const state = base64url(crypto.getRandomValues(new Uint8Array(32)))
      const challenge = base64url(new Uint8Array(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(verifier))))
      sessionStorage.setItem(pkceKey, JSON.stringify({ verifier, state, created: Date.now() }))
      const query = new URLSearchParams({ client_id: config.clientId, response_type: 'code',
        redirect_uri: config.redirectUri, scope: config.scope, state, code_challenge: challenge,
        code_challenge_method: 'S256', response_mode: 'query' })
      window.location.assign(config.authority + '/authorize?' + query)
    } catch (e) { error.value = e instanceof Error ? e.message : 'No se pudo iniciar sesión.' }
  }

  async function developmentLogin() {
    if (!devEnabled || !devSubject.value.trim()) return
    error.value = ''
    persist({ subject: devSubject.value.trim() })
    try { await loadTenants() }
    catch (e) { error.value = e instanceof Error ? e.message : 'Error de sesión.' }
  }

  async function initialize() {
    busy.value = true
    try {
      const saved = sessionStorage.getItem(storageKey)
      if (saved) session.value = JSON.parse(saved) as Session
      const params = new URLSearchParams(window.location.search)
      if (params.has('code') || params.has('error')) {
        window.history.replaceState({}, '', window.location.pathname)
        const pending = JSON.parse(sessionStorage.getItem(pkceKey) ?? 'null') as
          { verifier: string; state: string; created: number } | null
        sessionStorage.removeItem(pkceKey)
        if (!pending || params.get('state') !== pending.state || Date.now() - pending.created > 600_000)
          throw new Error('La solicitud de inicio de sesión expiró o no es válida.')
        if (params.has('error')) throw new Error('Entra rechazó el inicio de sesión.')
        const config = entraConfig()
        const response = await fetch(config.authority + '/token', {
          method: 'POST', headers: { 'Content-Type': 'application/x-www-form-urlencoded' },
          body: new URLSearchParams({ client_id: config.clientId, grant_type: 'authorization_code',
            code: params.get('code') ?? '', redirect_uri: config.redirectUri,
            code_verifier: pending.verifier, scope: config.scope }),
        })
        if (!response.ok) throw new Error('No se pudo completar el inicio de sesión con Entra.')
        const token = await response.json() as { access_token?: string; expires_in?: number }
        if (!token.access_token || !token.expires_in) throw new Error('Respuesta de Entra inválida.')
        persist({ token: token.access_token, expiresAt: Date.now() + token.expires_in * 1000 - 30_000 })
      }
      if (signedIn.value) await loadTenants()
    } catch (e) { error.value = e instanceof Error ? e.message : 'Error de sesión.' }
    finally { busy.value = false }
  }

  function logout() {
    session.value = {}
    tenants.value = []
    tenantId.value = ''
    error.value = ''
    sessionStorage.removeItem(storageKey)
    sessionStorage.removeItem(pkceKey)
  }
  return { tenants, tenantId, role, error, busy, devSubject, isDevelopment, signedIn, headers,
    login, developmentLogin, initialize, logout }
})
