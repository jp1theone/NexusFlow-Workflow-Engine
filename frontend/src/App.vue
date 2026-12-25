<script setup lang="ts">
import SessionBar from './components/SessionBar.vue'
</script>

<template>
  <div class="app-shell">
    <header class="topbar">
      <RouterLink
        class="brand"
        to="/"
        aria-label="NexusFlow, editor"
      >
        <span class="brand-mark">N</span>
        <span>Nexus<span class="brand-accent">Flow</span></span>
      </RouterLink>
      <SessionBar />
    </header>
    <RouterView />
  </div>
</template>
