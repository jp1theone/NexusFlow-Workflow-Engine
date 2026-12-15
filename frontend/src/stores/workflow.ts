import { defineStore } from 'pinia'
import { ref } from 'vue'
import type { Edge, Node } from '@xyflow/vue'
import type { WorkflowNodeType } from '../workflow/contract'

export interface CanvasNodeData extends Record<string, unknown> {
  label: string
  workflowType: WorkflowNodeType
  config: Record<string, unknown>
}

export type CanvasNode = Node<CanvasNodeData>
export type CanvasEdge = Edge

export const useWorkflowStore = defineStore('workflow', () => {
  const name = ref('Mi primer workflow')
  const nodes = ref<CanvasNode[]>([
    {
      id: 'manual',
      type: 'input',
      position: { x: 140, y: 170 },
      data: { label: 'Manual Trigger', workflowType: 'ManualTrigger', config: {} },
    },
    {
      id: 'transform',
      position: { x: 390, y: 170 },
      data: { label: 'Transform', workflowType: 'Transform', config: {} },
    },
    {
      id: 'end',
      type: 'output',
      position: { x: 640, y: 170 },
      data: { label: 'End', workflowType: 'End', config: {} },
    },
  ])
  const edges = ref<CanvasEdge[]>([
    { id: 'manual-transform', source: 'manual', target: 'transform', animated: false },
    { id: 'transform-end', source: 'transform', target: 'end', animated: false },
  ])
  const nextNodeId = ref(1)

  function addNode(type: WorkflowNodeType, position: { x: number; y: number }) {
    const id = `node-${nextNodeId.value++}`
    nodes.value = [...nodes.value, {
      id,
      position,
      data: { label: typeLabel(type), workflowType: type, config: {} },
    }]
  }

  function reset() {
    name.value = 'Mi primer workflow'
    nodes.value = []
    edges.value = []
    nextNodeId.value = 1
  }

  return { name, nodes, edges, addNode, reset }
})

function typeLabel(type: WorkflowNodeType): string {
  return type === 'HttpRequest' ? 'HTTP Request' : type
}
