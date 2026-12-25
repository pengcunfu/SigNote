<script setup lang="ts">
defineProps<{ size?: number }>()
</script>

<template>
  <svg :width="size ?? 18" :height="size ?? 18" viewBox="0 0 64 64" aria-hidden="true">
    <rect x="0" y="0" width="64" height="64" rx="15" fill="#F97316" />
    <path d="M16 20 30 32 16 44" stroke="#FFFBF1" stroke-width="6.2" stroke-linecap="round" stroke-linejoin="round" />
    <path d="M36 44h12" stroke="#7C2D12" stroke-width="6.2" stroke-linecap="round" />
  </svg>
</template>
