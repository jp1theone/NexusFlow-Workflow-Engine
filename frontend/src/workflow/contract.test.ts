import { describe, expect, it } from 'vitest'
import type { CanvasEdge, CanvasNode } from '../stores/workflow'
import { serializeWorkflow, validateWorkflow } from './contract'

describe('workflow contract', () => {
  it('serializes the canvas without editor-only positions', () => {
    const nodes = [
      canvasNode('start', 'ManualTrigger', 10, 20),
      canvasNode('end', 'End', 80, 20),
    ]
    const edges = [canvasEdge('start-end', 'start', 'end')]

    expect(serializeWorkflow('Linear', nodes, edges)).toEqual({
      schemaVersion: 1,
      name: 'Linear',
      nodes: [
        { id: 'start', type: 'ManualTrigger', config: {} },
        { id: 'end', type: 'End', config: {} },
      ],
      edges: [{ from: 'start', to: 'end' }],
    })
  })

  it('keeps connection ports when serializing branches', () => {
    const edges = [canvasEdge('condition-approved', 'condition', 'approved', 'true')]

    expect(serializeWorkflow('Branch', [], edges).edges[0]).toEqual({
      from: 'condition',
      to: 'approved',
      fromPort: 'true',
    })
  })

  it('validates the generated workflow against the shared JSON Schema', () => {
    const result = validateWorkflow(serializeWorkflow(
      'Linear',
      [canvasNode('start', 'ManualTrigger'), canvasNode('end', 'End')],
      [canvasEdge('start-end', 'start', 'end')],
    ))

    expect(result).toEqual({ valid: true, errors: [] })
  })

  it('returns schema paths when a canvas node has an unsupported type', () => {
    const workflow = serializeWorkflow(
      'Invalid',
      [canvasNode('start', 'ManualTrigger'), canvasNode('bad', 'End')],
      [canvasEdge('start-bad', 'start', 'bad')],
    )
    workflow.nodes[1].type = 'NotAWorkflowNode' as never

    const result = validateWorkflow(workflow)

    expect(result.valid).toBe(false)
    expect(result.errors).toContainEqual({
      path: '/nodes/1/type',
      message: 'must be equal to one of the allowed values',
    })
  })
})

function canvasNode(
  id: string,
  workflowType: CanvasNode['data']['workflowType'],
  x = 0,
  y = 0,
): CanvasNode {
  return {
    id,
    position: { x, y },
    data: { label: workflowType, workflowType, config: {} },
  }
}

function canvasEdge(id: string, source: string, target: string, sourceHandle?: string): CanvasEdge {
  return { id, source, target, sourceHandle }
}
