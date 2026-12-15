import { createRouter, createWebHistory } from 'vue-router'
import WorkflowEditorView from './views/WorkflowEditorView.vue'

export const router = createRouter({
  history: createWebHistory(),
  routes: [{ path: '/', name: 'workflow-editor', component: WorkflowEditorView }],
})
