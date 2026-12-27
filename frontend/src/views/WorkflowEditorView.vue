<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { VueFlow, Handle, Position, addEdge, setupVueFlow, type Connection } from '@xyflow/vue'
import { useWorkflowStore } from '../stores/workflow'
import { serializeWorkflow, validateWorkflow, workflowNodeTypes, type WorkflowNodeType } from '../workflow/contract'
import { getWorkflow, listWorkflows, saveWorkflow, type WorkflowSummary } from '../workflow/api'
import { useSessionStore } from '../stores/session'

const store = useWorkflowStore()
const { screenToFlowPosition } = setupVueFlow()
const serialized = ref('')
const errors = ref<string[]>([])
const hasExport = computed(() => serialized.value.length > 0)
const session = useSessionStore()
const workflows = ref<WorkflowSummary[]>([])
const nextCursor = ref<string | null>(null)
const workflowId = ref<string>()
const etag = ref<string>()
const message = ref('')
const busy = ref(false)
const canEdit = computed(() => ['Owner', 'Admin', 'Builder'].includes(session.role ?? ''))
let generation = 0

function newWorkflow() {
  workflowId.value = undefined
  etag.value = undefined
  serialized.value = ''
  errors.value = []
  store.load({ schemaVersion: 1, name: 'Nuevo workflow', nodes: [
    { id: 'manual', type: 'ManualTrigger', config: {} },
    { id: 'end', type: 'End', config: {} },
  ], edges: [{ from: 'manual', to: 'end' }] })
  message.value = ''
}

async function refreshList(append = false) {
  const current = generation
  const page = await listWorkflows(append ? nextCursor.value ?? undefined : undefined)
  if (current !== generation) return
  workflows.value = append ? [...workflows.value, ...page.items] : page.items
  nextCursor.value = page.nextCursor
}

async function perform(action: () => Promise<void>) {
  const current = generation
  busy.value = true
  message.value = ''
  try { await action() }
  catch (e) { if (current === generation) message.value = e instanceof Error ? e.message : 'Error de workflow.' }
  finally { if (current === generation) busy.value = false }
}

async function openWorkflow(id: string) {
  await perform(async () => {
    const current = generation
    const result = await getWorkflow(id)
    if (current !== generation) return
    store.load(result.draft.definition)
    workflowId.value = result.draft.workflowId
    etag.value = result.etag
    serialized.value = ''
    errors.value = []
    message.value = 'Borrador cargado.'
  })
}

async function persistWorkflow() {
  await perform(async () => {
    const current = generation
    const definition = serializeWorkflow(store.name, store.nodes, store.edges)
    const validation = validateWorkflow(definition)
    if (!validation.valid) {
      message.value = validation.errors.map(e => e.path + ': ' + e.message).join('; ')
      return
    }
    const result = await saveWorkflow(definition, workflowId.value, etag.value)
    if (current !== generation) return
    workflowId.value = result.draft.workflowId
    etag.value = result.etag
    message.value = 'Borrador guardado.'
    await refreshList()
  })
}

watch(() => session.tenantId, (tenant) => {
  generation++
  busy.value = false
  workflows.value = []
  nextCursor.value = null
  newWorkflow()
  if (tenant) void perform(() => refreshList())
}, { immediate: true })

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
      <section
        v-if="session.tenantId"
        class="workflow-list"
      >
        <div class="section-eyebrow">
          WORKFLOWS
        </div>
        <button
          class="button-secondary"
          type="button"
          :disabled="busy || !canEdit"
          @click="newWorkflow"
        >
          Nuevo borrador
        </button>
        <button
          v-for="item in workflows"
          :key="item.workflowId"
          class="palette-node"
          type="button"
          :disabled="busy"
          @click="openWorkflow(item.workflowId)"
        >
          {{ item.name }}
        </button>
        <button
          v-if="nextCursor"
          class="button-secondary"
          type="button"
          :disabled="busy"
          @click="perform(() => refreshList(true))"
        >
          Más
        </button>
      </section>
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
            v-if="session.tenantId && canEdit"
            class="button-primary"
            type="button"
            :disabled="busy"
            @click="persistWorkflow"
          >
            Guardar borrador
          </button>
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

      <p
        v-if="message"
        class="workflow-message"
        role="status"
      >
        {{ message }}
      </p>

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
              <Handle
                type="target"
                :position="Position.Left"
              />
              <span class="node-card-kicker">{{ data.workflowType }}</span>
              <span class="node-card-label">{{ data.label }}</span>
              <Handle
                type="source"
                :position="Position.Right"
              />
            </div>
          </template>
          <template #node-input="{ data }">
            <div class="workflow-node-card trigger-card">
              <span class="node-card-kicker">TRIGGER</span>
              <span class="node-card-label">{{ data.label }}</span>
              <Handle
                type="source"
                :position="Position.Right"
              />
            </div>
          </template>
          <template #node-output="{ data }">
            <div class="workflow-node-card end-card">
              <Handle
                type="target"
                :position="Position.Left"
              />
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
