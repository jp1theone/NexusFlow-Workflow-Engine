import { useSessionStore } from '../stores/session'
import type { WorkflowDocument } from './contract'

export interface WorkflowSummary { workflowId: string; name: string; updatedAt: string }
export interface WorkflowPage { items: WorkflowSummary[]; nextCursor: string | null }
export interface WorkflowDraft {
  workflowId: string
  definition: WorkflowDocument
  createdAt: string
  updatedAt: string
}
export class WorkflowConflict extends Error {}

async function request(path: string, options: RequestInit = {}) {
  const session = useSessionStore()
  const response = await fetch('/api/v1/workflows' + path, {
    ...options,
    headers: { ...session.headers(), ...options.headers },
  })
  if (response.status === 412) throw new WorkflowConflict('El borrador cambió. Recárgalo antes de guardar.')
  if (!response.ok) {
    const problem = await response.json().catch(() => null) as { title?: string } | null
    throw new Error(problem?.title ?? ('Error de API: ' + response.status))
  }
  return response
}

export async function listWorkflows(cursor?: string): Promise<WorkflowPage> {
  const query = cursor ? '?cursor=' + encodeURIComponent(cursor) : ''
  return (await request(query)).json() as Promise<WorkflowPage>
}

export async function getWorkflow(id: string) {
  return readDraft(await request('/' + encodeURIComponent(id)))
}

export async function saveWorkflow(definition: WorkflowDocument, id?: string, etag?: string) {
  if (id && !etag) throw new Error('Falta el ETag del borrador.')
  const path = id ? '/' + encodeURIComponent(id) + '/draft' : ''
  return readDraft(await request(path, {
    method: id ? 'PUT' : 'POST',
    headers: { 'Content-Type': 'application/json', ...(etag ? { 'If-Match': etag } : {}) },
    body: JSON.stringify(definition),
  }))
}

async function readDraft(response: Response) {
  const etag = response.headers.get('ETag')
  if (!etag) throw new Error('La API no devolvió el ETag del borrador.')
  return { draft: await response.json() as WorkflowDraft, etag }
}
