<script lang="ts">
  import { onMount } from 'svelte';
  import Icon from '$lib/components/Icon.svelte';
  import { api } from '$lib/api';
  import { renderMarkdown } from '$lib/markdown';
  import { describeToolActivity } from '$lib/tool-labels';
  import { createTranscript } from '$lib/transcript';
  import type { TranscriptView } from '$lib/transcript';
  import type { ConversationTranscript } from '@earendil-works/pi-durable';

  let {
    slug,
    activeChapterId = null,
    onEditDone,
    onResponseDone,
    mode = 'book',
    onClose,
    visible = true,
  }: {
    slug: string;
    activeChapterId?: string | null;
    onEditDone?: (chapterId: string) => void;
    onResponseDone?: () => void;
    mode?: 'book' | 'knowledge';
    onClose?: () => void;
    visible?: boolean;
  } = $props();

  const transcriptSlug = mode === 'knowledge' ? '__shared__' : slug;
  let transcript: ConversationTranscript = createTranscript(transcriptSlug);

  let view = $state<TranscriptView | null>(null);
  let live = $state<any>(null);
  let pendingUser = $state('');
  let loaded = $state(false);
  let streaming = $state(false);
  let recovering = $state(false);
  let reconnecting = $state(false);
  let watchGeneration = 0;
  let retryTimer: ReturnType<typeof setTimeout> | null = null;
  let input = $state('');
  let chatError = $state('');
  let chatContainer: HTMLDivElement;
  let stickToBottom = true;
  let abortController: AbortController | null = null;
  let currentSessionId = $state<string | null>(null);

  let copiedText = $state<string | null>(null);
  let copyTimer: ReturnType<typeof setTimeout> | null = null;
  let textareaEl: HTMLTextAreaElement | null = null;

  let llmSettings = $state<any>(null);
  let selectedModel = $state('');
  let modelSaving = $state(false);
  let modelGroups = $derived.by(() => {
    const groups: Array<[string, any[]]> = [];
    for (const provider of llmSettings?.providers ?? []) {
      if (provider.configured && provider.models?.length) groups.push([provider.id, provider.models]);
    }
    return groups;
  });

  let suggestions = $derived(
    mode === 'knowledge'
      ? [
          { k: '🔎', t: 'Find gaps', d: 'what the notes are missing', p: 'Review the shared knowledge base and list the most important gaps, with a short note on why each matters.' },
          { k: '🧵', t: 'Connect entries', d: 'find links between topics', p: 'Look through the shared knowledge base and point out connections between entries that are not yet linked.' },
          { k: '📝', t: 'Summarize a category', d: 'pull the key facts together', p: 'Summarize the key facts in the most populated knowledge base category, with links to the entries.' },
          { k: '⚖️', t: 'Check contradictions', d: 'where sources disagree', p: 'Scan the shared knowledge base for contradictions or duplicated facts and list them plainly.' },
        ]
      : [
          { k: '📖', t: 'Continue the chapter', d: 'pick up where the prose stops', p: 'Continue the current chapter from where it stops. Match the established voice and keep the scene moving.' },
          { k: '✂️', t: 'Tighten the prose', d: 'cut filler, sharpen rhythm', p: 'Tighten the prose in the current chapter. Cut filler and repetition and sharpen the rhythm, but keep every event and line of dialogue.' },
          { k: '🧭', t: "What's next?", d: 'three directions for the next scene', p: 'Give me three concrete directions the next scene could take, with the trade-offs of each. Do not write the scene yet.' },
          { k: '🪄', t: 'Critique the chapter', d: 'pacing, voice, continuity', p: "Critique the current chapter: pacing, voice, dialogue, and continuity. Be specific and honest, then name the top three fixes." },
        ],
  );

  let entries = $derived.by(() => (view?.items ?? []).filter((item) => item.kind === 'entry') as any[]);
  let lastEntryId = $derived.by(() => (entries.length ? entries[entries.length - 1].entry.id : 0));
  let hasMessages = $derived(entries.some((item: any) => item.entry.kind === 'pi.user' || item.entry.kind === 'pi.assistant'));
  let results = $derived.by(() => {
    const map = new Map<string, any>();
    for (const item of entries) {
      const entry = item.entry;
      if (entry.kind !== 'pi.tool-result') continue;
      for (const message of entry.model ?? []) {
        if (message?.toolCallId) map.set(message.toolCallId, message);
      }
    }
    return map;
  });
  let pendingVisible = $derived(
    !!pendingUser &&
    !entries.some(
      (item: any) =>
        item.entry.kind === 'pi.user' &&
        userText(item.entry).trim() === pendingUser.trim(),
    ),
  );
  let liveMessage = $derived(live?.generation?.message ?? null);
  let liveContent = $derived(contentBlocks(liveMessage));
  let liveTools = $derived.by(() => {
    const map = new Map<string, any>();
    for (const slot of live?.tools ?? []) map.set(slot.callId, slot);
    return map;
  });

  function contentBlocks(message: any): any[] {
    const content = message?.content;
    if (Array.isArray(content)) return content;
    if (typeof content === 'string' && content) return [{ type: 'text', text: content }];
    return [];
  }

  function textOf(message: any): string {
    const content = message?.content;
    if (typeof content === 'string') return content;
    if (!Array.isArray(content)) return '';
    return content
      .filter((block: any) => block?.type === 'text' && typeof block.text === 'string')
      .map((block: any) => block.text)
      .join('');
  }

  function userText(entry: any): string {
    const raw = textOf(entry?.model?.[0]) || entry?.data?.text || '';
    if (raw.startsWith('[Context:')) {
      const end = raw.indexOf('\n\n');
      if (end >= 0) return raw.slice(end + 2);
    }
    return raw;
  }

  function assistantText(entry: any): string {
    return (entry?.model ?? [])
      .flatMap((message: any) => contentBlocks(message).filter((block: any) => block?.type === 'text').map((block: any) => block.text))
      .join('\n\n');
  }

  function assistantBlocksOf(entry: any): any[] {
    return (entry?.model ?? []).flatMap((message: any) => contentBlocks(message));
  }

  function toolOutput(result: any, slot: any): string {
    if (result) {
      const text = textOf(result);
      if (text) return text;
      if (typeof result.content === 'string') return result.content;
      try { return JSON.stringify(result.content ?? ''); } catch { return ''; }
    }
    if (slot?.output) return String(slot.output);
    if (slot?.details) {
      try { return JSON.stringify(slot.details); } catch { return ''; }
    }
    return '';
  }

  function toolTone(result: any, slot: any): 'ok' | 'run' | 'bad' | 'idle' {
    if (result?.isError || slot?.isError) return 'bad';
    if (result) return 'ok';
    if (slot && slot.status !== 'done') return 'run';
    return 'idle';
  }

  function lastTextIndex(content: any[]): number {
    let last = -1;
    content.forEach((block, index) => {
      if (block?.type === 'text' && block.text) last = index;
    });
    return last;
  }

  function itemKey(item: any): string {
    if (item.kind === 'entry') return `e${item.entry.id}`;
    if (item.kind === 'gap') return `g${item.after}-${item.upTo}`;
    return 'earlier';
  }

  function formatTime(ts?: number): string {
    if (!ts) return '';
    const diff = Date.now() - ts;
    if (diff < 60_000) return 'just now';
    if (diff < 3_600_000) return `${Math.floor(diff / 60_000)}m ago`;
    return new Date(ts).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
  }

  async function copyMessage(text: string) {
    try {
      await navigator.clipboard.writeText(text);
      copiedText = text;
      if (copyTimer) clearTimeout(copyTimer);
      copyTimer = setTimeout(() => { copiedText = null; }, 1500);
    } catch { }
  }

  function autoResize() {
    const el = textareaEl;
    if (!el) return;
    el.style.height = 'auto';
    el.style.height = Math.min(el.scrollHeight, 260) + 'px';
  }

  function handleKeydown(e: KeyboardEvent) {
    if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); send(); }
  }

  async function fetchTranscriptPage(limit = 100) {
    const res = await fetch(`/api/books/${encodeURIComponent(transcriptSlug)}/chat/entries?limit=${limit}&order=descending`);
    if (!res.ok) throw new Error(`Failed to load chat (${res.status})`);
    return res.json();
  }

  async function loadTranscript() {
    try {
      const page = await fetchTranscriptPage(100);
      const list = [...(page.items ?? [])].reverse();
      const before = page.next && list.length ? list[0].id - 1 : undefined;
      view = transcript.merge({ entries: list, before } as any);
      if (pendingUser) {
        const found = view.items.some(
          (item: any) =>
            item.kind === 'entry' &&
            item.entry.kind === 'pi.user' &&
            userText(item.entry).trim() === pendingUser.trim(),
        );
        if (found) pendingUser = '';
      }
    } catch (err: any) {
      if (!view) chatError = err.message || 'Failed to load chat';
    } finally {
      loaded = true;
      requestAnimationFrame(() => {
        if (chatContainer && stickToBottom) chatContainer.scrollTop = chatContainer.scrollHeight;
      });
    }
  }

  async function loadEarlier() {
    try {
      view = await transcript.loadEarlier({} as any);
    } catch (err: any) {
      chatError = err.message || 'Failed to load earlier messages';
    }
  }

  async function fillGap(gap: any) {
    try {
      view = await transcript.fillGap(gap, {} as any);
    } catch (err: any) {
      chatError = err.message || 'Failed to load messages';
    }
  }

  function sendSuggestion(prompt: string) {
    void send(prompt);
  }

  function applyTranscript(merged: TranscriptView) {
    view = merged;
    if (pendingUser) {
      const found = merged.items.some((item: any) =>
        item.kind === 'entry' &&
        item.entry.kind === 'pi.user' &&
        userText(item.entry).trim() === pendingUser.trim(),
      );
      if (found) pendingUser = '';
    }
  }

  function applyLive(next: any) {
    live = next;
  }

  function clearRetryTimer() {
    if (retryTimer) {
      clearTimeout(retryTimer);
      retryTimer = null;
    }
  }

  function scheduleRetry(fn: () => void, attempt: number) {
    clearRetryTimer();
    const delay = Math.min(1000 * Math.pow(2, Math.min(attempt, 4)), 10000);
    const generation = watchGeneration;
    retryTimer = setTimeout(() => {
      retryTimer = null;
      if (generation !== watchGeneration) return;
      fn();
    }, delay);
  }

  function resumeActiveRun() {
    if (mode !== 'book' || streaming) return;
    const generation = ++watchGeneration;
    clearRetryTimer();
    let attached = false;
    let attempts = 0;

    const finish = () => {
      if (generation !== watchGeneration) return;
      attached = false;
      recovering = false;
      reconnecting = false;
      streaming = false;
      live = null;
      abortController = null;
      pendingUser = '';
      clearRetryTimer();
      onResponseDone?.();
      void loadTranscript();
    };

    const open = () => {
      if (generation !== watchGeneration) return;
      if (streaming && !attached) return;
      let controller: AbortController | null = null;
      const wasAttached = attached;
      controller = api.watchChat(
        slug,
        finish,
        () => {
          if (generation !== watchGeneration) return;
          abortController = null;
          if (!attached) {
            // Probe failed before seeing an active run: retry silently.
            if (attempts >= 2) return;
            scheduleRetry(() => open(), attempts++);
            return;
          }
          reconnecting = true;
          const attempt = attempts++;
          scheduleRetry(() => {
            if (generation !== watchGeneration || !streaming) return;
            void loadTranscript().finally(() => {
              if (generation === watchGeneration && streaming) open();
            });
          }, attempt);
        },
        {
          transcript,
          onTranscript: (merged) => {
            if (generation !== watchGeneration) return;
            if (attached) reconnecting = false;
            applyTranscript(merged);
          },
          onLive: (next) => {
            if (generation !== watchGeneration) return;
            if (attached) reconnecting = false;
            applyLive(next);
          },
          onActive: () => {
            if (generation !== watchGeneration) {
              controller?.abort();
              return;
            }
            if (streaming && !attached) {
              controller?.abort();
              return;
            }
            attached = true;
            attempts = 0;
            recovering = false;
            reconnecting = false;
            streaming = true;
            stickToBottom = true;
            abortController = controller;
            requestAnimationFrame(() => {
              if (chatContainer && stickToBottom) chatContainer.scrollTop = chatContainer.scrollHeight;
            });
          },
          onIdle: wasAttached ? undefined : () => {},
        },
      );
    };
    open();
  }

  async function send(textOverride?: string) {
    const msg = (textOverride ?? input).trim();
    if (!msg || streaming) return;

    const generation = ++watchGeneration;
    clearRetryTimer();
    chatError = '';
    input = '';
    if (textareaEl) textareaEl.style.height = 'auto';
    pendingUser = msg;
    streaming = true;
    stickToBottom = true;
    requestAnimationFrame(() => {
      if (chatContainer) chatContainer.scrollTop = chatContainer.scrollHeight;
    });

    const onTranscript = applyTranscript;
    const onLive = applyLive;
    const onDone = () => {
      if (generation !== watchGeneration || recovering) return;
      streaming = false;
      reconnecting = false;
      live = null;
      pendingUser = '';
      abortController = null;
      clearRetryTimer();
      onResponseDone?.();
      void loadTranscript();
    };
    const finishRecovery = () => {
      if (generation !== watchGeneration || !recovering) return;
      recovering = false;
      reconnecting = false;
      streaming = false;
      live = null;
      abortController = null;
      pendingUser = '';
      chatError = '';
      clearRetryTimer();
      onResponseDone?.();
      void loadTranscript();
    };
    let recoverAttempts = 0;
    const openRecoveryWatch = () => {
      if (generation !== watchGeneration || !recovering) return;
      const markConnected = () => {
        if (generation !== watchGeneration) return;
        reconnecting = false;
        chatError = '';
      };
      abortController = api.watchChat(
        slug,
        finishRecovery,
        () => {
          if (generation !== watchGeneration || !recovering) return;
          abortController = null;
          reconnecting = true;
          chatError = '';
          const attempt = recoverAttempts++;
          scheduleRetry(() => {
            if (generation !== watchGeneration || !recovering) return;
            void loadTranscript().finally(() => {
              if (generation === watchGeneration && recovering) openRecoveryWatch();
            });
          }, attempt);
        },
        {
          transcript,
          onTranscript: (merged) => { markConnected(); onTranscript(merged); },
          onLive: (next) => { markConnected(); onLive(next); },
        },
      );
    };
    const recoverStream = async () => {
      if (mode === 'knowledge' || recovering || generation !== watchGeneration) return;
      recovering = true;
      reconnecting = true;
      streaming = true;
      live = null;
      chatError = '';
      recoverAttempts = 0;
      abortController?.abort();
      abortController = null;
      try {
        await loadTranscript();
      } catch {}
      if (generation !== watchGeneration || !recovering) return;
      openRecoveryWatch();
    };
    const onError = (err: string, recoverable?: boolean) => {
      if (generation !== watchGeneration) return;
      if (mode === 'book' && recoverable) {
        void recoverStream();
        return;
      }
      chatError = err;
      streaming = false;
      reconnecting = false;
      live = null;
      abortController = null;
    };

    if (mode === 'knowledge') {
      abortController = api.knowledgeChat(
        msg,
        currentSessionId ?? '',
        () => {},
        onDone,
        onError,
        undefined,
        undefined,
        undefined,
        { transcript, onTranscript, onLive },
      );
    } else {
      abortController = api.chat(
        slug,
        msg,
        () => {},
        onDone,
        onError,
        undefined,
        undefined,
        undefined,
        {
          activeChapterId,
          sessionId: currentSessionId,
          onEditDone,
          onSessionInfo: (id) => { currentSessionId = id; },
          transcript,
          onTranscript,
          onLive,
        },
      );
    }
  }

  async function stop() {
    if (!streaming) return;
    watchGeneration++;
    clearRetryTimer();
    abortController?.abort();
    abortController = null;
    try {
      if (mode === 'knowledge') {
        if (currentSessionId) await api.abortKnowledgeChat(currentSessionId).catch(() => {});
      } else {
        await api.abortChat(slug);
      }
      recovering = false;
      reconnecting = false;
      streaming = false;
      live = null;
      pendingUser = '';
      await loadTranscript();
    } catch (err: any) {
      chatError = err.message || 'Failed to stop';
      recovering = false;
      reconnecting = false;
      streaming = false;
    }
  }

  async function retry() {
    if (streaming || mode === 'knowledge') return;
    chatError = '';
    try {
      const { lastUserMessage } = await api.getLastUserMessage(slug);
      if (!lastUserMessage) {
        chatError = 'No previous message to retry';
        return;
      }
      await send(lastUserMessage);
    } catch (err: any) {
      chatError = err.message || 'Failed to retry';
    }
  }

  async function startNewSession() {
    try {
      watchGeneration++;
      clearRetryTimer();
      abortController?.abort();
      abortController = null;
      recovering = false;
      reconnecting = false;
      streaming = false;
      if (mode === 'knowledge') {
        currentSessionId = (await api.createNewKnowledgeChatSession()).sessionId;
      } else {
        currentSessionId = (await api.createNewChatSession(slug)).sessionId;
      }
      transcript = createTranscript(transcriptSlug);
      view = null;
      live = null;
      pendingUser = '';
      chatError = '';
      streaming = false;
      loaded = false;
      await loadTranscript();
    } catch (err: any) {
      chatError = err.message || 'Failed to create new session';
    }
  }

  async function clearHistory() {
    if (!confirm('Clear all chat history?')) return;
    try {
      if (mode === 'knowledge') {
        if (currentSessionId) await fetch(`/api/knowledge/chat/session/${currentSessionId}`, { method: 'DELETE' });
        await api.clearChatHistory('__shared__');
      } else {
        await api.clearChatHistory(slug, currentSessionId ?? undefined);
      }
    } catch { }
    await startNewSession();
  }

  async function changeModel(event: Event) {
    const value = (event.target as HTMLSelectElement).value;
    if (!value) return;
    const [provider, ...rest] = value.split('/');
    const modelId = rest.join('/');
    selectedModel = value;
    try { localStorage.setItem(`chat-model-${slug}`, value); } catch { }
    if (mode !== 'book') return;
    modelSaving = true;
    try {
      await api.setChatModel(slug, provider, modelId);
    } catch (err: any) {
      chatError = err.message || 'Could not switch model';
    } finally {
      modelSaving = false;
    }
  }

  onMount(async () => {
    if (mode === 'knowledge') {
      try { currentSessionId = (await api.getKnowledgeChatSession()).sessionId; } catch { }
    } else {
      try { currentSessionId = (await api.getChatSession(slug)).sessionId; } catch { }
    }

    await loadTranscript();
    if (mode === 'book') {
      void resumeActiveRun();
    }

    if (mode === 'book') {
      try {
        llmSettings = await api.getLlmSettings();
        let model = '';
        try {
          const info = await api.getChatModel(slug);
          model = `${info.model.provider}/${info.model.modelId}`;
        } catch { }
        if (!model) {
          const stored = localStorage.getItem(`chat-model-${slug}`);
          model = stored || `${llmSettings.default.provider}/${llmSettings.default.model}`;
        }
        selectedModel = model;
      } catch { }
    }
  });

  $effect(() => {
    const _items = view?.items;
    const _live = liveContent;
    const _pending = pendingUser;
    const _visible = visible;
    const el = chatContainer;
    if (_visible && el && stickToBottom) el.scrollTop = el.scrollHeight;
  });
</script>

{#snippet toolCard(call, result, slot)}
  {@const tone = toolTone(result, slot)}
  {@const output = toolOutput(result, slot)}
  <details class="proc" open={tone === 'run'}>
    <summary class="proc-head">
      <span class="st" class:ok={tone === 'ok'} class:run={tone === 'run'} class:bad={tone === 'bad'}>
        {tone === 'run' ? '●' : tone === 'bad' ? '✕' : tone === 'ok' ? '✓' : '⊘'}
      </span>
      <span class="name">{call?.name ?? 'tool'}</span>
      <span class="arg">{describeToolActivity(call?.name ?? 'tool', call?.arguments ?? {}).label}</span>
      <span class="chev">▾</span>
    </summary>
    {#if output}
      <div class="proc-body"><pre>{output}</pre></div>
    {/if}
  </details>
{/snippet}

{#snippet assistantBlocks(content, isLive)}
  {#each content as block, index (index)}
    {#if block?.type === 'text' && block.text}
      <div class="prose markdown">
        {@html renderMarkdown(block.text)}
        {#if isLive && index === lastTextIndex(content)}<span class="cursor-blink"></span>{/if}
      </div>
    {:else if block?.type === 'thinking' && (block.thinking || block.text)}
      <details class="thinking" open={isLive && index === content.length - 1}>
        <summary>thinking</summary>
        <pre>{block.thinking ?? block.text}</pre>
      </details>
    {:else if block?.type === 'toolCall'}
      {@render toolCard(block, results.get(block.id), liveTools.get(block.id))}
    {/if}
  {/each}
{/snippet}

{#snippet entryView(entry)}
  {#if entry.kind === 'pi.user'}
    <div class="msg-user">
      <div class="author">
        {entry.byTaskId ? 'Agent loop' : 'You'}
        {#if entry.model?.[0]?.timestamp}<span class="when">{formatTime(entry.model[0].timestamp)}</span>{/if}
      </div>
      <div class="body">{userText(entry)}</div>
    </div>
  {:else if entry.kind === 'pi.assistant'}
    <div class="msg-assistant">
      {@render assistantBlocks(assistantBlocksOf(entry), false)}
      {#if entry.model?.[0]?.errorMessage && entry.id === lastEntryId}
        <div class="notice error">⚠ {entry.model[0].errorMessage}</div>
      {/if}
      {#if assistantText(entry)}
        <button class="copy-btn" onclick={() => copyMessage(assistantText(entry))} title="Copy message">
          {copiedText === assistantText(entry) ? 'Copied' : 'Copy'}
        </button>
      {/if}
    </div>
  {:else if entry.kind === 'pi.compaction'}
    <div class="divider">context compacted</div>
  {:else if entry.kind === 'pi.reset'}
    <div class="divider">context reset</div>
  {/if}
{/snippet}

<div class="chat-panel">
  <div class="panel-header">
    <div class="panel-heading">
      <span class="assistant-badge"><Icon name="sparkles" size={15} /></span>
      <div class="panel-title-group">
        <h3 class="panel-title">{mode === 'knowledge' ? 'Research assistant' : 'Assistant'}</h3>
        <p class="panel-sub">{mode === 'knowledge' ? 'Shared knowledge base' : 'Ask about this book'}</p>
      </div>
    </div>
    <div class="session-controls">
      <button class="icon-btn" title="New session" onclick={startNewSession}><Icon name="plus" size={16} /></button>
      {#if hasMessages}
        <button class="icon-btn" onclick={clearHistory} title="Clear chat history"><Icon name="trash" size={15} /></button>
      {/if}
      {#if onClose}
        <button class="icon-btn" title="Close chat" aria-label="Close chat" onclick={onClose}><Icon name="close" size={16} /></button>
      {/if}
    </div>
  </div>

  <div
    class="transcript"
    bind:this={chatContainer}
    aria-live="polite"
    onscroll={(e) => {
      const el = e.currentTarget;
      stickToBottom = el.scrollHeight - el.scrollTop - el.clientHeight < 80;
    }}
  >
    <div class="transcript-inner">
      {#if !loaded}
        <div class="load-hint">Loading conversation…</div>
      {:else if !hasMessages && !pendingUser && liveContent.length === 0 && !streaming}
        <div class="hero">
          <h1>
            {#if mode === 'knowledge'}
              What should we <em>research</em>?
            {:else}
              What should we <em>write</em>?
            {/if}
          </h1>
          <p>
            {#if mode === 'knowledge'}
              Ask about the shared knowledge base, connect entries, or send the assistant to fill the gaps.
            {:else}
              Ask for a continuation, a rewrite, a critique. The assistant can read the book, check the wiki, and edit chapters.
            {/if}
          </p>
          <div class="suggestions">
            {#each suggestions as item}
              <button type="button" class="suggestion" onclick={() => sendSuggestion(item.p)}>
                <div class="k">{item.k}</div>
                <div class="t">{item.t}</div>
                <div class="d">{item.d}</div>
              </button>
            {/each}
          </div>
        </div>
      {/if}

      {#each view?.items ?? [] as item (itemKey(item))}
        {#if item.kind === 'earlier'}
          <button class="load-more" onclick={loadEarlier}>Load earlier messages</button>
        {:else if item.kind === 'gap'}
          <button class="load-more" onclick={() => fillGap(item)}>Load missing messages</button>
        {:else if item.kind === 'entry'}
          {@render entryView(item.entry)}
        {/if}
      {/each}

      {#if pendingVisible}
        <div class="msg-user">
          <div class="author">You</div>
          <div class="body">{pendingUser}</div>
        </div>
      {/if}

      {#if liveContent.length}
        <div class="msg-assistant">
          {@render assistantBlocks(liveContent, true)}
        </div>
      {/if}

      {#if chatError}
        <div class="notice error">⚠ {chatError}</div>
      {/if}
    </div>
  </div>

  <div class="composer-wrap">
    <div class="status-line">
      {#if streaming}<span class="live">{reconnecting ? '● reconnecting…' : '● working'}</span>{/if}
      {#if modelSaving}<span>switching model…</span>{/if}
    </div>
    <form class="composer" onsubmit={(e) => { e.preventDefault(); send(); }}>
      <textarea
        bind:this={textareaEl}
        bind:value={input}
        placeholder={mode === 'knowledge' ? 'Ask the research assistant…' : 'Ask the assistant to write, edit, or check something…'}
        disabled={streaming}
        onkeydown={handleKeydown}
        oninput={autoResize}
        rows="1"
      ></textarea>
      <div class="bar">
        {#if mode === 'book' && modelGroups.length > 0}
          <select
            class="model-select"
            bind:value={selectedModel}
            onchange={changeModel}
            title="Model for this conversation"
          >
            {#if selectedModel && !modelGroups.some(([provider, models]) => models.some((model) => `${provider}/${model.id}` === selectedModel))}
              <option value={selectedModel}>{selectedModel}</option>
            {/if}
            {#each modelGroups as [provider, models]}
              <optgroup label={provider}>
                {#each models as model}
                  <option value={`${provider}/${model.id}`}>{model.name || model.id}</option>
                {/each}
              </optgroup>
            {/each}
          </select>
        {/if}
        <span class="grow"></span>
        {#if streaming}
          <button type="button" class="btn" onclick={stop} title="Stop the response">Stop</button>
        {:else if mode === 'book' && hasMessages}
          <button type="button" class="btn" onclick={retry} title="Retry the last message">Retry</button>
        {/if}
        <button type="submit" class="btn primary" disabled={streaming || !input.trim()}>
          Send ↵
        </button>
      </div>
    </form>
  </div>
</div>

<style>

  .chat-panel {
    display: flex;
    flex-direction: column;
    height: 100%;
    min-height: 0;
    background: var(--bg-primary);
  }

  .panel-header {
    flex-shrink: 0;
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 10px;
    padding: 13px 16px;
    border-bottom: 1px solid var(--border);
    background: var(--bg-elevated);
  }

  .panel-heading {
    display: flex;
    align-items: center;
    gap: 10px;
    min-width: 0;
  }

  .assistant-badge {
    width: 32px;
    height: 32px;
    border-radius: 10px;
    background: var(--accent-soft);
    color: var(--accent);
    display: flex;
    align-items: center;
    justify-content: center;
    flex-shrink: 0;
  }

  .panel-title {
    font-size: 15px;
    line-height: 1.15;
  }

  .panel-sub {
    font-size: 10.5px;
    color: var(--text-muted);
    margin-top: 1px;
  }

  .session-controls {
    display: flex;
    gap: 4px;
    align-items: center;
  }

  .icon-btn {
    width: 30px;
    height: 30px;
    display: flex;
    align-items: center;
    justify-content: center;
    border: none;
    background: transparent;
    color: var(--text-secondary);
    border-radius: 8px;
  }

  .icon-btn:hover {
    background: var(--bg-secondary);
    color: var(--text-primary);
  }

  .transcript {
    flex: 1;
    min-height: 0;
    overflow-y: auto;
    padding: 22px 18px 32px;
  }

  .transcript-inner {
    max-width: 760px;
    margin: 0 auto;
    display: flex;
    flex-direction: column;
    gap: 18px;
  }

  .hero {
    margin: 4vh auto 0;
    max-width: 620px;
  }

  .hero h1 {
    font-family: var(--font-serif);
    font-size: clamp(28px, 6vw, 42px);
    line-height: 1.08;
    letter-spacing: -0.02em;
    color: var(--text-primary);
  }

  .hero h1 em {
    color: var(--accent);
    font-style: italic;
  }

  .hero p {
    color: var(--text-secondary);
    font-size: 14px;
    line-height: 1.65;
    margin-top: 9px;
  }

  .suggestions {
    display: grid;
    grid-template-columns: repeat(auto-fill, minmax(170px, 1fr));
    gap: 10px;
    margin-top: 18px;
  }

  .suggestion {
    text-align: left;
    border: 1px solid var(--border);
    background: var(--bg-elevated);
    border-radius: 12px;
    padding: 12px 13px;
    transition: transform 0.12s, border-color 0.12s, box-shadow 0.12s;
  }

  .suggestion:hover {
    transform: translateY(-2px);
    border-color: var(--border-strong);
    box-shadow: var(--shadow-sm);
  }

  .suggestion .k {
    font-size: 18px;
    line-height: 1;
  }

  .suggestion .t {
    font-weight: 600;
    font-size: 13.5px;
    margin-top: 5px;
  }

  .suggestion .d {
    font-size: 11.5px;
    color: var(--text-secondary);
    margin-top: 1px;
  }

  .msg-user {
    padding: 2px 0 2px 14px;
    border-left: 3px solid var(--accent);
  }

  .msg-user .author {
    font-size: 10px;
    font-weight: 700;
    letter-spacing: 0.09em;
    text-transform: uppercase;
    color: var(--accent);
    margin-bottom: 3px;
  }

  .msg-user .when {
    margin-left: 6px;
    font-weight: 400;
    letter-spacing: 0;
    text-transform: none;
    color: var(--text-muted);
  }

  .msg-user .body {
    font-size: 15.5px;
    line-height: 1.6;
    white-space: pre-wrap;
    word-break: break-word;
  }

  .msg-assistant {
    min-width: 0;
  }

  .msg-assistant .prose {
    font-size: 14.5px;
    line-height: 1.68;
    color: var(--text-primary);
    overflow-wrap: anywhere;
  }

  .prose > :first-child { margin-top: 0; }
  .prose > :last-child { margin-bottom: 0; }
  .prose p { margin: 0.55em 0; }
  .prose h1, .prose h2, .prose h3 {
    font-family: var(--font-serif);
    line-height: 1.2;
    margin: 1.1em 0 0.4em;
  }
  .prose h1 { font-size: 1.5em; }
  .prose h2 { font-size: 1.3em; }
  .prose h3 { font-size: 1.1em; }
  .prose ul, .prose ol { padding-left: 1.3em; margin: 0.4em 0; }
  .prose li { margin: 0.2em 0; }
  .prose code {
    font-family: var(--font-mono);
    font-size: 0.86em;
    background: var(--bg-secondary);
    padding: 1px 5px;
    border-radius: 4px;
  }
  .prose pre {
    background: var(--bg-secondary);
    border: 1px solid var(--border);
    padding: 12px 14px;
    border-radius: 8px;
    overflow-x: auto;
    margin: 0.6em 0;
    font-size: 12.5px;
    line-height: 1.5;
  }
  .prose pre code { background: none; padding: 0; font-size: inherit; }
  .prose a { color: var(--accent); text-underline-offset: 2px; }
  .prose blockquote {
    margin: 0.6em 0;
    padding-left: 12px;
    border-left: 3px solid var(--border-strong);
    color: var(--text-secondary);
  }
  .prose table {
    border-collapse: collapse;
    font-size: 13px;
    display: block;
    max-width: 100%;
    overflow-x: auto;
  }
  .prose th, .prose td { border: 1px solid var(--border); padding: 4px 10px; }
  .prose th { background: var(--bg-secondary); }
  .prose hr { border: none; border-top: 1px solid var(--border); margin: 12px 0; }
  .prose strong { font-weight: 600; }

  .thinking {
    font-size: 12px;
    color: var(--text-secondary);
    border-left: 2px dashed var(--border-strong);
    padding: 2px 0 2px 10px;
    margin: 6px 0;
    max-height: 180px;
    overflow: auto;
  }

  .thinking summary {
    cursor: pointer;
    font-size: 10px;
    font-weight: 700;
    letter-spacing: 0.08em;
    text-transform: uppercase;
    color: var(--text-muted);
  }

  .thinking pre {
    margin: 6px 0 0;
    white-space: pre-wrap;
    font-family: var(--font-mono);
    font-size: 11px;
    line-height: 1.5;
  }

  .copy-btn {
    margin-top: 5px;
    background: none;
    border: none;
    padding: 2px 0;
    color: var(--text-muted);
    font-size: 10.5px;
    cursor: pointer;
  }

  .copy-btn:hover {
    color: var(--accent);
  }

  .cursor-blink::after {
    content: '▍';
    color: var(--accent);
    animation: blink 1s steps(2) infinite;
    margin-left: 1px;
  }

  @keyframes blink { 50% { opacity: 0; } }

  .proc {
    border: 1px solid var(--border);
    background: var(--bg-elevated);
    border-radius: 9px;
    overflow: hidden;
    margin: 6px 0;
    font-size: 12.5px;
  }

  .proc-head {
    display: flex;
    align-items: center;
    gap: 8px;
    padding: 7px 10px;
    cursor: pointer;
    user-select: none;
    list-style: none;
  }

  .proc-head::-webkit-details-marker { display: none; }

  .proc-head:hover {
    background: var(--bg-secondary);
  }

  .proc-head .st {
    width: 14px;
    text-align: center;
    font-weight: 700;
    font-family: var(--font-mono);
    font-size: 11px;
  }

  .proc-head .st.ok { color: var(--success); }
  .proc-head .st.run {
    color: var(--accent);
    animation: pulse 1s ease-in-out infinite alternate;
  }

  @keyframes pulse { from { opacity: 0.35; } }

  .proc-head .name {
    font-family: var(--font-mono);
    font-size: 11.5px;
    font-weight: 600;
  }

  .proc-head .arg {
    flex: 1;
    min-width: 0;
    font-family: var(--font-mono);
    font-size: 11px;
    color: var(--text-secondary);
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
  }

  .proc-head .chev {
    font-size: 10px;
    color: var(--text-muted);
  }

  .proc-body {
    border-top: 1px solid var(--border);
    background: var(--bg-primary);
  }

  .proc-body pre {
    margin: 0;
    padding: 10px 11px;
    font-family: var(--font-mono);
    font-size: 11px;
    line-height: 1.55;
    white-space: pre-wrap;
    word-break: break-word;
    max-height: 280px;
    overflow: auto;
  }

  .notice {
    align-self: center;
    font-size: 11.5px;
    color: var(--text-secondary);
    background: var(--bg-secondary);
    padding: 5px 12px;
    border-radius: 99px;
    max-width: 90%;
    text-align: center;
  }

  .notice.error {
    color: var(--error);
    background: var(--error-bg);
  }

  .composer-wrap {
    flex-shrink: 0;
    padding: 0 16px 16px;
  }

  .status-line {
    max-width: 760px;
    margin: 0 auto 6px;
    min-height: 16px;
    display: flex;
    gap: 8px;
    align-items: center;
    font-size: 11px;
    color: var(--text-muted);
  }

  .status-line .live { color: var(--accent); }

  .composer {
    max-width: 760px;
    margin: 0 auto;
    background: var(--bg-elevated);
    border: 1px solid var(--border-strong);
    border-radius: 14px;
    box-shadow: var(--shadow-sm);
    transition: border-color 0.15s;
  }

  .composer:focus-within {
    border-color: var(--accent);
  }

  .composer textarea {
    width: 100%;
    border: 0;
    outline: none;
    resize: none;
    padding: 12px 14px 4px;
    background: transparent;
    color: var(--text-primary);
    font-size: 15px;
    line-height: 1.5;
    min-height: 44px;
    max-height: 260px;
    overflow-y: auto;
  }

  .composer .bar {
    display: flex;
    align-items: center;
    gap: 8px;
    padding: 6px 8px 8px 10px;
  }

  .model-select {
    max-width: 220px;
    border: 1px solid var(--border);
    border-radius: 8px;
    background: var(--bg-primary);
    color: var(--text-secondary);
    font-size: 11.5px;
    padding: 4px 6px;
  }

  .grow { flex: 1; }

  .composer .btn {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    height: 34px;
    padding: 0 13px;
    border: 1px solid var(--border);
    border-radius: 9px;
    background: var(--bg-primary);
    color: var(--text-primary);
    font-size: 12.5px;
    font-weight: 500;
  }

  .composer .btn:hover:not(:disabled) {
    border-color: var(--border-strong);
  }

  .composer .btn.primary {
    background: var(--accent);
    border-color: var(--accent);
    color: #fff;
  }

  .composer .btn.primary:hover:not(:disabled) {
    background: var(--accent-hover);
  }

  .composer .btn:disabled {
    opacity: 0.45;
    cursor: not-allowed;
  }

  @media (max-width: 600px) {
    .transcript { padding: 16px 12px 24px; }
    .composer-wrap { padding: 0 12px 12px; }
    .model-select { max-width: 150px; }
    .hero h1 { font-size: 30px; }
    .suggestions { grid-template-columns: 1fr; }
  }


  .load-hint {
    padding: 24px;
    text-align: center;
    color: var(--text-muted);
    font-size: 12.5px;
  }

  .divider {
    align-self: center;
    display: flex;
    align-items: center;
    gap: 10px;
    width: 100%;
    font-size: 10px;
    font-weight: 700;
    letter-spacing: 0.08em;
    text-transform: uppercase;
    color: var(--text-muted);
  }

  .divider::before,
  .divider::after {
    content: '';
    flex: 1;
    height: 1px;
    background: var(--border);
  }

  .load-more {
    align-self: center;
    border: 1px solid var(--border);
    border-radius: 99px;
    background: var(--bg-elevated);
    color: var(--text-secondary);
    font-size: 11.5px;
    padding: 5px 12px;
  }

  .load-more:hover {
    color: var(--text-primary);
    border-color: var(--border-strong);
  }

  .proc-head .st.bad {
    color: var(--error);
  }


</style>
