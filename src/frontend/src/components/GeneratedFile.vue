<template>
  <div :id="`artifact-${file.fileId}`" tabindex="-1" :class="script ? 'script-inline-block' : 'html-deck-card'">
    <div class="file-row">
      <AppIcon :name="script ? 'code' : 'download'" size="20" />
      <div class="file-body">
        <div :class="script ? 'script-filename' : 'html-deck-card-title'">{{ file.fileName }}</div>
        <div v-if="script" class="script-meta">{{ file.lineCount }} lines · {{ language }}</div>
        <div v-else class="html-deck-card-meta">
          <strong v-if="file.replacesFileId && !superseded">Corrected version · </strong>
          {{ /^\d+$/.test(file.slideCount) ? `${file.slideCount} slides` : file.slideCount }}
          <span v-if="file.createdAt"> · {{ file.createdAt }}</span>
        </div>
      </div>
      <span v-if="superseded" class="artifact-expired">Superseded — use the corrected version</span>
      <span v-else-if="expired" class="artifact-expired">Expired — ask to regenerate</span>
      <div v-else class="file-actions">
        <button
          v-if="script && file.content"
          type="button"
          class="script-copy-btn"
          :aria-label="`Copy ${file.fileName}`"
          @click="copy"
        >
          {{ copyLabel }}
        </button>
        <button
          v-if="!script && /\.html$/i.test(file.fileName)"
          type="button"
          class="html-deck-card-btn html-deck-card-btn--preview"
          :aria-label="`Preview ${file.fileName}`"
          @click="$emit('preview', file)"
        >
          Preview
        </button>
        <a
          :class="script ? 'script-download-btn' : 'html-deck-card-btn'"
          :href="`/api/download/${script ? 'script' : 'file'}/${encodeURIComponent(file.fileId)}`"
          :download="file.fileName"
          :aria-label="`Download ${file.fileName}`"
          @click="$emit('download')"
        >Download</a>
      </div>
    </div>
    <p v-if="file.description">{{ file.description }}</p>
    <details v-if="script && !expired && !superseded && file.content">
      <summary>View script</summary>
      <pre class="script-code"><code>{{ file.content }}</code></pre>
    </details>
    <span v-if="copyError" role="alert">Copy failed. Open the script and copy it manually.</span>
  </div>
</template>

<script setup>
import { computed, onBeforeUnmount, ref } from "vue";
import AppIcon from "./AppIcon.vue";

const props = defineProps({
  file: { type: Object, required: true },
  superseded: Boolean,
  now: { type: Number, required: true },
});
defineEmits(["preview", "download"]);
const script = computed(() => props.file.type === "script_ready");
const language = computed(() => ({
  powershell: "PowerShell", bicep: "Bicep", arm: "ARM template", bash: "Bash",
})[props.file.language] || props.file.language);
const expired = computed(() =>
  props.file.expired || (props.file.expiresUtc && Date.parse(props.file.expiresUtc) <= props.now),
);
const copyLabel = ref("Copy");
const copyError = ref(false);
let timer;
async function copy() {
  copyError.value = false;
  try {
    await navigator.clipboard.writeText(props.file.content);
    copyLabel.value = "Copied";
    clearTimeout(timer);
    timer = setTimeout(() => { copyLabel.value = "Copy"; }, 1500);
  } catch {
    copyError.value = true;
  }
}
onBeforeUnmount(() => clearTimeout(timer));
</script>

<style scoped>
.html-deck-card, .script-inline-block {
  margin-top: 12px;
  padding: 12px 14px;
  border: 1px solid var(--border);
  border-radius: var(--radius);
  background: var(--surface);
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  overflow-wrap: anywhere;
}
.file-row, .file-actions {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}
.file-body { flex: 1 1 160px; min-width: 0; font-weight: 500; }
.html-deck-card:focus, .script-inline-block:focus { outline: 2px solid var(--accent); }
.html-deck-card-meta, .script-meta, .artifact-expired, p {
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  color: var(--text-muted);
  font-weight: 400;
}
button, a {
  padding: 6px 12px;
  border: 1px solid var(--border);
  border-radius: var(--radius);
  background: var(--surface);
  color: var(--ink);
  font: inherit;
  cursor: pointer;
  text-decoration: none;
}
button:hover { background: var(--hover); }
a { background: var(--accent); color: var(--surface); border-color: var(--accent); }
a:hover { background: var(--accent-hover); }
summary { cursor: pointer; margin-top: 8px; }
pre {
  margin: 8px 0 0;
  padding: 12px;
  background: var(--code-bg);
  color: var(--surface);
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  max-height: 350px;
  overflow: auto;
}
pre, pre code { font-family: var(--font-mono); }
</style>
