import schema from '@contracts/workflow.schema.json'
import Ajv2020 from 'ajv/dist/2020'
import type { AnySchema, ErrorObject } from 'ajv'
import type { CanvasEdge, CanvasNode } from '../stores/workflow'

export const workflowNodeTypes = [
  'ManualTrigger',
  'WebhookTrigger',
  'Condition',
  'Transform',
  'ForEach',
  'Merge',
  'Delay',
  'HttpRequest',
  'End',
] as const

export type WorkflowNodeType = (typeof workflowNodeTypes)[number]

export interface WorkflowDocument {
  schemaVersion: 1
  name: string
  nodes: Array<{ id: string; type: WorkflowNodeType; config: Record<string, unknown> }>
  edges: Array<{ from: string; to: string; fromPort?: string; toPort?: string }>
}

const ajv = new Ajv2020({ allErrors: true, strict: false })
const validateSchema = ajv.compile<WorkflowDocument>(schema as AnySchema)

export interface WorkflowValidation {
  valid: boolean
  errors: Array<{ path: string; message: string }>
}

export function serializeWorkflow(
  name: string,
  nodes: CanvasNode[],
  edges: CanvasEdge[],
): WorkflowDocument {
  return {
    schemaVersion: 1,
    name,
    nodes: nodes.map(({ id, data }) => ({
      id,
      type: data.workflowType,
      config: data.config,
    })),
    edges: edges.map(({ source, target, sourceHandle, targetHandle }) => ({
      from: source,
      to: target,
      ...(sourceHandle ? { fromPort: sourceHandle } : {}),
      ...(targetHandle ? { toPort: targetHandle } : {}),
    })),
  }
}

export function validateWorkflow(workflow: WorkflowDocument): WorkflowValidation {
  const valid = validateSchema(workflow)
  const errors = (validateSchema.errors ?? []).map((error: ErrorObject) => ({
    path: error.instancePath || '/',
    message: error.message ?? 'No cumple el contrato del workflow',
  }))
  return { valid: Boolean(valid), errors }
}
