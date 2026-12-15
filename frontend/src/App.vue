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
      <span class="prototype-badge">Prototipo Sprint 1</span>
    </header>
    <RouterView />
  </div>
</template>
