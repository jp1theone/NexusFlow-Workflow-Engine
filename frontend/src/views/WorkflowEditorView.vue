<script setup lang="ts">
import { computed, ref } from 'vue'
import { VueFlow, addEdge, setupVueFlow, type Connection } from '@xyflow/vue'
import { useWorkflowStore } from '../stores/workflow'
import { serializeWorkflow, validateWorkflow, workflowNodeTypes, type WorkflowNodeType } from '../workflow/contract'

const store = useWorkflowStore()
const { screenToFlowPosition } = setupVueFlow()
const serialized = ref('')
const errors = ref<string[]>([])
const hasExport = computed(() => serialized.value.length > 0)

function startDrag(event: DragEvent, type: WorkflowNodeType) {
  event.dataTransfer?.setData('application/nexusflow-node', type)
  if (event.dataTransfer) event.dataTransfer.effectAllowed = 'move'
}

function dropNode(event: DragEvent) {
  const type = event.dataTransfer?.getData('application/nexusflow-node') as WorkflowNodeType | undefined
  if (!type || !workflowNodeTypes.includes(type)) return
  store.addNode(type, screenToFlowPosition({ x: event.clientX, y: event.clientY }))
}

function connect(connection: Connection) {
  store.edges = addEdge({ ...connection, id: `edge-${globalThis.crypto.randomUUID()}` }, store.edges)
}

function exportWorkflow() {
  const workflow = serializeWorkflow(store.name, store.nodes, store.edges)
  const result = validateWorkflow(workflow)
  errors.value = result.errors.map((error) => `${error.path}: ${error.message}`)
  serialized.value = JSON.stringify(workflow, null, 2)
}

function typeLabel(type: WorkflowNodeType) {
  return type === 'HttpRequest' ? 'HTTP Request' : type
}
</script>

<template>
  <main class="workspace">
    <aside class="palette-panel">
      <div class="section-eyebrow">
        CONSTRUCTOR
      </div>
      <h1>Nodos</h1>
      <p class="muted">
        Arrastra un nodo al canvas para agregarlo.
      </p>
      <div class="node-palette">
        <button
          v-for="type in workflowNodeTypes"
          :key="type"
          class="palette-node"
          :draggable="true"
          type="button"
          @dragstart="startDrag($event, type)"
        >
          <span
            class="node-dot"
            :class="`node-dot-${type.toLowerCase()}`"
          />
          {{ typeLabel(type) }}
          <span
            class="drag-indicator"
            aria-hidden="true"
          >⠿</span>
        </button>
      </div>
      <div class="palette-note">
        <span class="note-icon">i</span>
        El catálogo inicial se basa en el JSON Schema compartido.
      </div>
    </aside>

    <section
      class="editor-column"
      aria-label="Editor de workflow"
    >
      <div class="editor-toolbar">
        <label class="workflow-name">
          <span>WORKFLOW</span>
          <input
            v-model="store.name"
            aria-label="Nombre del workflow"
            maxlength="200"
          >
        </label>
        <div class="toolbar-actions">
          <button
            class="button-secondary"
            type="button"
            @click="store.reset"
          >
            Limpiar canvas
          </button>
          <button
            class="button-primary"
            type="button"
            @click="exportWorkflow"
          >
            <span aria-hidden="true">↗</span> Exportar JSON
          </button>
        </div>
      </div>

      <div
        class="canvas-frame"
        @drop.prevent="dropNode"
        @dragover.prevent
      >
        <VueFlow
          v-model:nodes="store.nodes"
          v-model:edges="store.edges"
          :default-viewport="{ zoom: 0.9, x: 60, y: 45 }"
          :min-zoom="0.25"
          :max-zoom="1.6"
          fit-view
          @connect="connect"
        >
          <template #node-default="{ data }">
            <div class="workflow-node-card">
              <span class="node-card-kicker">{{ data.workflowType }}</span>
              <span class="node-card-label">{{ data.label }}</span>
            </div>
          </template>
          <template #node-input="{ data }">
            <div class="workflow-node-card trigger-card">
              <span class="node-card-kicker">TRIGGER</span>
              <span class="node-card-label">{{ data.label }}</span>
            </div>
          </template>
          <template #node-output="{ data }">
            <div class="workflow-node-card end-card">
              <span class="node-card-kicker">FIN</span>
              <span class="node-card-label">{{ data.label }}</span>
            </div>
          </template>
        </VueFlow>
        <div class="canvas-tip">
          <span>⌘</span> Arrastra para mover <i /> Arrastra desde un punto para conectar
        </div>
      </div>

      <section
        v-if="hasExport"
        class="export-panel"
        aria-live="polite"
      >
        <div class="export-heading">
          <div>
            <div class="section-eyebrow">
              RESULTADO
            </div>
            <h2>JSON del workflow</h2>
          </div>
          <span
            class="validation-badge"
            :class="errors.length ? 'invalid' : 'valid'"
          >
            {{ errors.length ? `${errors.length} errores de esquema` : 'JSON válido' }}
          </span>
        </div>
        <ul
          v-if="errors.length"
          class="validation-errors"
        >
          <li
            v-for="error in errors"
            :key="error"
          >
            {{ error }}
          </li>
        </ul>
        <pre>{{ serialized }}</pre>
      </section>
    </section>
  </main>
</template>
