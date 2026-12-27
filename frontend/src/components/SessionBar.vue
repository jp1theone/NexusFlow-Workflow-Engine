<script setup lang="ts">
import { onMounted } from 'vue'
import { useSessionStore } from '../stores/session'

const session = useSessionStore()
onMounted(() => { void session.initialize() })
</script>

<template>
  <div class="session-bar">
    <span v-if="session.busy">Cargando sesión…</span>
    <template v-else-if="session.signedIn">
      <label class="tenant-select">
        Tenant
        <select
          v-model="session.tenantId"
          aria-label="Tenant activo"
        >
          <option
            v-if="!session.tenants.length"
            value=""
          >Sin membresías</option>
          <option
            v-for="tenant in session.tenants"
            :key="tenant.tenantId"
            :value="tenant.tenantId"
          >
            {{ tenant.displayName }} ({{ tenant.role }})
          </option>
        </select>
      </label>
      <button
        class="button-secondary"
        type="button"
        @click="session.logout()"
      >
        Cerrar sesión
      </button>
    </template>
    <template v-else-if="session.isDevelopment">
      <form
        class="session-bar"
        @submit.prevent="session.developmentLogin()"
      >
        <input
          v-model="session.devSubject"
          aria-label="Identidad de desarrollo"
          placeholder="Subject de desarrollo"
          required
        >
        <button
          class="button-primary"
          type="submit"
        >
          Entrar local
        </button>
      </form>
    </template>
    <button
      v-else
      class="button-primary"
      type="button"
      @click="session.login()"
    >
      Entrar con Entra
    </button>
  </div>
  <p
    v-if="session.error"
    class="session-error"
    role="alert"
  >
    {{ session.error }}
  </p>
</template>
