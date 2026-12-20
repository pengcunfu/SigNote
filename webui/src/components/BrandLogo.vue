<script setup lang="ts">
defineProps<{ size?: number }>()
</script>

<template>
  <svg :width="size ?? 18" :height="size ?? 18" viewBox="0 0 64 64" aria-hidden="true">
    <rect x="0" y="0" width="64" height="64" rx="15" fill="#F59E0B" />
    <path d="M0 46c0 10 6 18 15 18h34c9 0 15-8 15-18v-8H0z" fill="#D97706" />
    <path d="M17 11h23l8 8v34H17z" fill="#FFFBF1" />
    <path d="M40 11v8h8z" fill="#E8DFCE" />
    <rect x="22" y="22" width="15" height="2.6" rx="1.3" fill="#B45309" />
    <rect x="22" y="29" width="21" height="1.9" rx="0.95" fill="#3F3A32" />
    <rect x="22" y="35" width="21" height="1.9" rx="0.95" fill="#3F3A32" />
    <rect x="22" y="41" width="16" height="1.9" rx="0.95" fill="#3F3A32" />
  </svg>
</template>
