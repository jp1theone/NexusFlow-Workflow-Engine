import { spawnSync } from 'node:child_process'
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'

const frontendDirectory = resolve(dirname(fileURLToPath(import.meta.url)), '..')
const repositoryDirectory = resolve(frontendDirectory, '..')
const openApiPath = resolve(repositoryDirectory, 'contracts/openapi.yaml')
const workflowSchemaPath = resolve(repositoryDirectory, 'contracts/workflow.schema.json')
const externalReference = /^([ \t]*)([A-Za-z0-9_-]+): \{ \$ref: \.\/workflow\.schema\.json \}$/gm

const openApi = readFileSync(openApiPath, 'utf8')
if (!externalReference.test(openApi)) {
  throw new Error('Expected an OpenAPI reference to workflow.schema.json.')
}
externalReference.lastIndex = 0

const workflowSchema = JSON.parse(readFileSync(workflowSchemaPath, 'utf8'))
const bundledSchema = JSON.parse(JSON.stringify(workflowSchema))
delete bundledSchema.$schema
delete bundledSchema.$id
const definitions = bundledSchema.$defs
delete bundledSchema.$defs
bundledSchema.properties.nodes.items = definitions.node
bundledSchema.properties.edges.items = definitions.edge

const bundledOpenApi = openApi.replaceAll(
  externalReference,
  (_, indentation, property) => {
    const inlineSchema = JSON.stringify(bundledSchema, null, 2)
      .split('\n')
      .map((line) => `${indentation}  ${line}`)
      .join('\n')
    return `${indentation}${property}:\n${inlineSchema}`
  },
)

const temporaryDirectory = mkdtempSync(resolve(tmpdir(), 'nexusflow-openapi-'))
const bundledOpenApiPath = resolve(temporaryDirectory, 'openapi.yaml')

try {
  writeFileSync(bundledOpenApiPath, bundledOpenApi)
  const result = spawnSync('dotnet', [
    'tool', 'run', 'kiota', 'generate',
    '--language', 'typescript',
    '--openapi', bundledOpenApiPath,
    '--class-name', 'NexusFlowApiClient',
    '--namespace-name', 'NexusFlow.ApiClient',
    '--output', 'src/api/generated',
  ], { cwd: frontendDirectory, stdio: 'inherit' })

  if (result.error) throw result.error
  if (result.status !== 0) {
    throw new Error(`Kiota exited with status ${result.status ?? 'unknown'}.`)
  }
} finally {
  rmSync(temporaryDirectory, { recursive: true, force: true })
}
