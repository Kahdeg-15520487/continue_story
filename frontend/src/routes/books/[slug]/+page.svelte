<script lang="ts">
  import { page } from '$app/stores';
  import { onMount } from 'svelte';
  import BookEditor from '$lib/components/BookEditor.svelte';
  import UploadZone from '$lib/components/UploadZone.svelte';
  import { visualViewport } from '$lib/viewport';
  import ChatPanel from '$lib/components/ChatPanel.svelte';
  import LorePanel from '$lib/components/LorePanel.svelte';
  import ChapterSidebar from '$lib/components/ChapterSidebar.svelte';
  import Icon from '$lib/components/Icon.svelte';
  import InlineEditMenu from '$lib/components/InlineEditMenu.svelte';
  import DiffOverlay from '$lib/components/DiffOverlay.svelte';
  import { api } from '$lib/api';
  import { toastError } from '$lib/toast.svelte.ts';
  import type { BookDetail, ConversionStatus } from '$lib/types';

  let slug = $derived($page.params.slug);
  let book: BookDetail | null = $state(null);
  let content = $state('');
  let loading = $state(true);
  let error = $state('');
  let isEditing = $state(false);
  let showChat = $state(false);
  let chatMounted = $state(false);
  let showLore = $state(false);
  type MobileView = 'write' | 'chapters' | 'wiki' | 'chat';
  let mobileView = $state<MobileView>('write');

  let editingTitle = $state(false);
  let titleInput = $state('');
  let titleSaving = $state(false);

  let selectedText = $state('');
  let selectionCoords = $state({ top: 0, left: 0 });
  let showInlineEdit = $state(false);
  let isAiEditing = $state(false);
  let diffState = $state<{ original: string; scratch: string } | null>(null);

  let activeChapterId: string | null = $state(null);
  let chapterSidebar: ChapterSidebar | null = $state(null);
  let lorePanel: LorePanel | null = $state(null);
  let editorRef: BookEditor | null = $state(null);

  onMount(() => {
    if (typeof window !== 'undefined' && window.innerWidth < 900) {
      sidebarCollapsed = true;
      showChat = false;
      showLore = false;
      mobileView = 'write';
    }
  });

  function setView(view: MobileView) {
    mobileView = view;
    showChat = view === 'chat';
    showLore = view === 'wiki';
    sidebarCollapsed = view !== 'chapters';
  }

  async function saveTitle() {
    if (!book || !titleInput.trim() || titleInput.trim() === book.title) {
      editingTitle = false;
      return;
    }
    titleSaving = true;
    try {
      const updated = await api.updateBook(slug, { title: titleInput.trim() });
      book = updated;
    } catch (err) {
      console.error('Failed to update title:', err);
      toastError('Failed to update title');
    } finally {
      titleSaving = false;
      editingTitle = false;
    }
  }

  function startEditTitle() {
    if (!book) return;
    titleInput = book.title;
    editingTitle = true;
  }

  // Reading position persistence
  const STORAGE_KEY = `reading-pos-${slug}`;

  function saveReadingPosition() {
    if (!activeChapterId) return;
    const wrapper = editorRef?.getWrapperEl();
    const scrollTop = wrapper?.scrollTop ?? 0;
    try {
      localStorage.setItem(STORAGE_KEY, JSON.stringify({ chapterId: activeChapterId, scrollTop }));
    } catch { }
  }

  function restoreReadingPosition(): { chapterId: string; scrollTop: number } | null {
    try {
      const raw = localStorage.getItem(STORAGE_KEY);
      if (!raw) return null;
      return JSON.parse(raw);
    } catch { return null; }
  }

  // Debounced scroll save
  let scrollSaveTimeout: ReturnType<typeof setTimeout> | null = null;
  function onEditorScroll() {
    if (scrollSaveTimeout) clearTimeout(scrollSaveTimeout);
    scrollSaveTimeout = setTimeout(saveReadingPosition, 500);
  }

  // Each resizable panel tracks its own width
  let loreWidth = $state(400);
  let chatWidth = $state(400);
  let activeResize: { key: 'lore' | 'chat'; x: number; startWidth: number } | null = null;
  let sidebarCollapsed = $state(false);

  // Persist panel state per book (derived so it tracks SPA navigation between books)
  let PANEL_KEY = $derived(`book-ui-${slug}`);

  function loadPanelState() {
    if (typeof window !== 'undefined' && window.innerWidth < 900) return;
    try {
      const raw = localStorage.getItem(PANEL_KEY);
      if (!raw) return;
      const s = JSON.parse(raw);
      if (typeof s.showChat === 'boolean') showChat = s.showChat;
      if (typeof s.showLore === 'boolean') showLore = s.showLore;
      if (typeof s.chatWidth === 'number') chatWidth = Math.max(280, Math.min(800, s.chatWidth));
      if (typeof s.loreWidth === 'number') loreWidth = Math.max(280, Math.min(800, s.loreWidth));
      if (typeof s.sidebarCollapsed === 'boolean') sidebarCollapsed = s.sidebarCollapsed;
    } catch { }
  }

  $effect(() => {
    if (mobileView === 'chapters' && sidebarCollapsed) mobileView = 'write';
  });

  // Keep the chat panel mounted once opened so switching tabs (or hiding the
  // panel) does not cancel an in-flight stream or lose live progress.
  $effect(() => {
    if (showChat) chatMounted = true;
  });

  $effect(() => {
    try {
      localStorage.setItem(PANEL_KEY, JSON.stringify({ showChat, showLore, chatWidth, loreWidth, sidebarCollapsed }));
    } catch { }
  });

  function startResize(key: 'lore' | 'chat') {
    return (e: MouseEvent) => {
      activeResize = {
        key,
        x: e.clientX,
        startWidth: key === 'lore' ? loreWidth : chatWidth,
      };
      document.addEventListener('mousemove', onResize);
      document.addEventListener('mouseup', stopResize);
      document.body.style.cursor = 'col-resize';
      document.body.style.userSelect = 'none';
    };
  }

  function onResize(e: MouseEvent) {
    if (!activeResize) return;
    const dx = activeResize.x - e.clientX;
    const next = Math.max(280, Math.min(800, activeResize.startWidth + dx));
    if (activeResize.key === 'lore') loreWidth = next;
    else chatWidth = next;
  }

  function stopResize() {
    activeResize = null;
    document.removeEventListener('mousemove', onResize);
    document.removeEventListener('mouseup', stopResize);
    document.body.style.cursor = '';
    document.body.style.userSelect = '';
  }

  // Keyboard resize for the panel handles (role=separator)
  function resizeKeydown(key: 'lore' | 'chat') {
    return (e: KeyboardEvent) => {
      if (e.key !== 'ArrowLeft' && e.key !== 'ArrowRight') return;
      e.preventDefault();
      const delta = e.key === 'ArrowLeft' ? -20 : 20;
      if (key === 'lore') loreWidth = Math.max(280, Math.min(800, loreWidth + delta));
      else chatWidth = Math.max(280, Math.min(800, chatWidth + delta));
    };
  }

  let conversionStatus: ConversionStatus | null = $state(null);
  let conversionElapsed = $state('');
  let conversionStartTime: number | null = null;
  let conversionPollInterval: ReturnType<typeof setInterval> | null = null;

  function startConversionPolling() {
    if (conversionPollInterval) return;
    conversionStartTime = Date.now();
    conversionPollInterval = setInterval(async () => {
      if (!slug) { clearInterval(conversionPollInterval!); conversionPollInterval = null; return; }
      try {
        const status = await api.getConversionStatus(slug);
        conversionStatus = status;

        if (conversionStartTime) {
          const secs = Math.round((Date.now() - conversionStartTime) / 1000);
          conversionElapsed = secs < 60 ? `${secs}s` : `${Math.floor(secs / 60)}m ${secs % 60}s`;
        }

        const updated = await api.getBook(slug);
        if (updated) {
          book = updated;
          if (updated.status === 'splitting' || updated.status === 'generating-lore') {
            // Keep polling, load content if we don't have it yet
            if (!content) {
              try {
                const result = await api.getBookContent(slug);
                content = result.content;
              } catch { /* not ready yet */ }
            }
          } else if (updated.status === 'ready' || updated.status === 'lore-ready') {
            clearInterval(conversionPollInterval!);
            conversionPollInterval = null;
            conversionStatus = null;
            conversionStartTime = null;
            // Refresh without flashing
            try {
              book = await api.getBook(slug);
              await loadChapterContent();
            } catch { /* ignore */ }
          } else if (updated.status === 'error') {
            clearInterval(conversionPollInterval!);
            conversionPollInterval = null;
            await loadChapterContent();
          }
        }
      } catch {
        clearInterval(conversionPollInterval!);
        conversionPollInterval = null;
      }
    }, 2000);
  }

  function handleUploaded(result: { sourceFile: string; status: string }) {
    loadBook();
    startConversionPolling();
  }

  let saveTimeout: ReturnType<typeof setTimeout> | null = null;
  let currentContent = $state('');
  let lastSavedContent = $state('');
  let saveStatus = $state<'clean' | 'dirty' | 'saving' | 'saved'>('clean');
  let savePromise: Promise<void> | null = null;

  async function debouncedSave(newContent: string) {
    if (saveTimeout) clearTimeout(saveTimeout);
    saveStatus = 'dirty';
    saveTimeout = setTimeout(async () => {
      saveTimeout = null;
      await saveContent(newContent).catch(() => {});
    }, 1000);
  }

  /** Persist the editor's current markdown, waiting for any in-flight save first. */
  async function saveContent(newContent: string) {
    if (!isEditing || !slug) return;
    if (savePromise) {
      try { await savePromise; } catch { /* previous save failed — retry below */ }
    }
    const saveChapterId = activeChapterId;
    saveStatus = 'saving';
    const p = (async () => {
      try {
        if (saveChapterId) {
          await api.saveChapter(slug, saveChapterId, newContent);
        } else {
          await api.saveBookContent(slug, newContent);
        }
        // Don't clobber the editor if the user switched chapters mid-save
        if (activeChapterId === saveChapterId) content = newContent;
        lastSavedContent = newContent;
        saveStatus = 'saved';
        chapterSidebar?.refresh();
      } catch (err) {
        console.error('Save failed:', err);
        toastError('Failed to save changes');
        saveStatus = 'dirty';
        throw err;
      }
    })();
    savePromise = p;
    try {
      await p;
    } finally {
      if (savePromise === p) savePromise = null;
    }
  }

  /** Save any pending edits immediately (chapter switch, lock, beforeunload). */
  async function flushPendingSave() {
    if (saveTimeout) {
      clearTimeout(saveTimeout);
      saveTimeout = null;
    }
    if (!isEditing || !slug) return;
    if (saveStatus === 'dirty' || saveStatus === 'saving') {
      await saveContent(currentContent);
    }
  }

  async function toggleEditing() {
    await flushPendingSave().catch(() => {});
    isEditing = !isEditing;
  }

  async function loadChapterContent() {
    if (!slug) return;

    const saved = restoreReadingPosition();

    // Try saved chapter first, then activeChapterId, then first chapter
    const tryChapterId = saved?.chapterId ?? activeChapterId;

    if (tryChapterId) {
      try {
        const chapter = await api.getChapter(slug, tryChapterId);
        if (chapter) {
          activeChapterId = tryChapterId;
          content = chapter.content;
          currentContent = chapter.content;
          lastSavedContent = chapter.content;
          saveStatus = 'clean';

          // Check for pending scratch file
          try {
            const scratch = await api.getScratchContent(slug, tryChapterId);
            if (scratch?.content) {
              diffState = { original: chapter.content, scratch: scratch.content };
              showInlineEdit = true;
            }
          } catch { /* no scratch file */ }

          // Restore scroll after render
          if (saved?.scrollTop) {
            setTimeout(() => {
              const wrapper = editorRef?.getWrapperEl();
              if (wrapper) wrapper.scrollTop = saved.scrollTop;
            }, 100);
          }
          return;
        }
      } catch { /* chapter not found */ }
    }

    try {
      const chapters = await api.listChapters(slug);
      if (chapters.length > 0) {
        activeChapterId = chapters[0].id;
        const chapter = await api.getChapter(slug, activeChapterId);
        if (chapter) {
          content = chapter.content;
          currentContent = chapter.content;
          lastSavedContent = chapter.content;
          saveStatus = 'clean';
          return;
        }
      }
    } catch { /* no chapters yet */ }

    try {
      const result = await api.getBookContent(slug);
      content = result.content;
      currentContent = result.content;
      lastSavedContent = result.content;
      saveStatus = 'clean';
    } catch { /* no content at all */ }
  }

  async function loadBook() {
    loading = true;
    error = '';
    try {
      book = await api.getBook(slug);
      if (book.status === 'ready' || book.status === 'lore-ready' || book.status === 'splitting' || book.status === 'generating-lore' || book.status === 'error') {
        await loadChapterContent();
        if (book.status === 'splitting' || book.status === 'generating-lore') {
          startConversionPolling();
        }
      } else if (book.status === 'converting') {
        startConversionPolling();
      }
    } catch (err: any) {
      error = err.message;
    } finally {
      loading = false;
    }
  }

  async function handleChapterSelect(id: string) {
    // Save scroll position of current chapter before switching
    saveReadingPosition();
    // Flush any pending edits so the previous chapter's changes are persisted
    await flushPendingSave().catch(() => {});
    // Dismiss diff UI but keep scratch file on disk (user must explicitly reject)
    diffState = null;
    showInlineEdit = false;
    if (!slug) return;
    try {
      const chapter = await api.getChapter(slug, id);
      if (chapter) {
        content = chapter.content;
        currentContent = chapter.content;
        lastSavedContent = chapter.content;
        saveStatus = 'clean';
        activeChapterId = id;

        // Check for pending scratch file
        try {
          const scratch = await api.getScratchContent(slug, id);
          if (scratch?.content) {
            diffState = { original: chapter.content, scratch: scratch.content };
          }
        } catch { /* no scratch file */ }

        // Save position immediately after switching so reload lands on the new chapter
        saveReadingPosition();
        if (typeof window !== 'undefined' && window.innerWidth < 900) setView('write');
      }
    } catch { /* ignore */ }
  }

  function handleTextSelect(text: string, _range: { from: number; to: number }, coords: { top: number; left: number }) {
    selectedText = text;
    selectionCoords = coords;
    showInlineEdit = !!text.trim();
  }

  async function handleEditDone(scratchPath: string) {
    isAiEditing = false;
    showInlineEdit = false;
    try {
      const result = await api.getScratchContent(slug, activeChapterId!);
      diffState = { original: content, scratch: result.content };
    } catch (err) {
      console.error('Failed to load scratch content:', err);
      toastError("Failed to load the agent's edit");
    }
  }

  function handleEditError(message: string) {
    isAiEditing = false;
    // Error is shown inside InlineEditMenu component itself
    console.error('Inline edit error:', message);
  }

  async function handleAcceptEdit() {
    if (!activeChapterId || !diffState) return;
    try {
      await api.acceptInlineEdit(slug, activeChapterId);
      diffState = null;
      await handleChapterSelect(activeChapterId);
      chapterSidebar?.refresh();
      editorRef?.focus();
    } catch (err) {
      console.error('Accept edit failed:', err);
      toastError('Failed to apply edit');
    }
  }

  async function handleRejectEdit() {
    if (!activeChapterId) return;
    try {
      await api.rejectInlineEdit(slug, activeChapterId);
    } catch {
      // Ignore — scratch might not exist
    }
    diffState = null;
    editorRef?.focus();
  }

  async function handleChatEditDone(chapterId: string) {
    // Clear old diff UI but do NOT delete the scratch file
    diffState = null;

    // Refresh chapter list in case agent created new chapters
    chapterSidebar?.refresh();

    if (chapterId !== activeChapterId) {
      await handleChapterSelect(chapterId);
    }

    try {
      const result = await api.getScratchContent(slug, chapterId);
      const chapter = await api.getChapter(slug, chapterId);
      if (chapter) {
        diffState = {
          original: chapter.content,
          scratch: result.content,
        };
        // NOTE: do NOT set showInlineEdit here — the diff renders from diffState alone,
        // and the floating InlineEditMenu would pop up at stale selection coordinates.
      }
    } catch (err: any) {
      console.error('Failed to load chat edit diff:', err);
      toastError('Failed to load the chat edit');
    }
  }

  function handleResponseDone() {
    // Refresh chapter list and wiki after agent finishes — it may have created chapters/entities
    chapterSidebar?.refresh();
    lorePanel?.refresh();
  }

  async function handleRetry() {
    const msg = book.errorMessage ?? '';
    if (msg.includes('splitting') || msg.includes('Splitting')) {
      await api.triggerChapterSplit(slug);
    } else {
      await api.triggerLoreGeneration(slug);
    }
    startConversionPolling();
  }

  onMount(() => {
    loadPanelState();
    loadBook();
  });

  let interruptedTasks: Array<{ id: number; taskType: string; description: string }> = $state([]);

  function jobStateLabel(state: string): string {
    switch (state) {
      case 'Succeeded': return '✅ Completed';
      case 'Processing': return '⏳ Processing...';
      case 'Enqueued': return '⏳ Queued...';
      case 'Failed': return '❌ Failed';
      default: return state;
    }
  }

  $effect(() => {
    if (book) {
      api.getAgentTasks(slug).then(tasks => {
        interruptedTasks = tasks.filter(t => t.status === 'interrupted');
      }).catch(() => {});
    }
  });
</script>

<svelte:head>
  <title>{$page.params.slug ? `${book?.title ?? 'Loading...'} — Story Engine` : 'Story Engine'}</title>
</svelte:head>

<svelte:window
  onbeforeunload={(e) => {
    if (saveStatus === 'dirty' || saveStatus === 'saving' || saveTimeout) {
      e.preventDefault();
      e.returnValue = '';
    }
  }}
  onkeydown={(e) => {
    // Escape closes the focused side panel (chat first, then wiki)
    if (e.key === 'Escape') {
      if (showChat) showChat = false;
      else if (showLore) showLore = false;
    }
    // Ctrl/Cmd+S flushes pending edits while editing
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 's') {
      if (isEditing) {
        e.preventDefault();
        flushPendingSave();
      }
    }
  }}
/>

{#if loading}
  <div class="loading-screen">Loading book...</div>
{:else if error}
  <div class="error-screen">
    <p>{error}</p>
    <div class="error-actions">
      <button class="btn" onclick={loadBook}>Retry</button>
      <a href="/" class="back-link">← Back to Library</a>
    </div>
  </div>
{:else if book}
  <div class="book-view" use:visualViewport>
    <header class="toolbar">
      <a href="/" class="icon-btn" title="Back to library" aria-label="Back to library">
        <Icon name="back" size={18} />
      </a>

      <div class="crumb">
        <a class="crumb-home" href="/">Library</a>
        <span class="crumb-sep"><Icon name="chevron" size={12} /></span>
        {#if editingTitle}
          <input
            class="title-input"
            type="text"
            bind:value={titleInput}
            onblur={saveTitle}
            onkeydown={(e) => { if (e.key === 'Enter') saveTitle(); if (e.key === 'Escape') editingTitle = false; }}
            disabled={titleSaving}
          />
        {:else}
          <button class="book-title" onclick={startEditTitle} title="Rename book">{book.title}</button>
        {/if}
      </div>

      <div class="toolbar-actions">
        {#if saveStatus === 'dirty'}
          <span class="save-pill dirty">Unsaved</span>
        {:else if saveStatus === 'saving'}
          <span class="save-pill"><span class="dot"></span>Saving</span>
        {:else if saveStatus === 'saved'}
          <span class="save-pill"><Icon name="check" size={12} /> Saved</span>
        {/if}

        <button class="btn btn-edit" onclick={toggleEditing}>
          {#if isEditing}
            <Icon name="check" size={15} /> Done
          {:else}
            <Icon name="edit" size={15} /> Edit
          {/if}
        </button>
        <button class="btn icon-only btn-wiki" class:active={showLore} onclick={() => (showLore = !showLore)} title="Wiki">
          <Icon name="wiki" size={17} />
        </button>
        <button class="btn icon-only btn-chat" class:active={showChat} onclick={() => (showChat = !showChat)} title="Assistant">
          <Icon name="chat" size={17} />
        </button>
      </div>
    </header>

    {#if interruptedTasks.length > 0}
      <div class="task-banner">
        <span>⚠️ Interrupted task{interruptedTasks.length > 1 ? 's' : ''}: {interruptedTasks.map(t => t.description).join(', ')}</span>
      </div>
    {/if}

    {#if showInlineEdit && isEditing}
      <InlineEditMenu
        bookSlug={slug}
        chapterId={activeChapterId ?? ''}
        bind:visible={showInlineEdit}
        position={selectionCoords}
        {selectedText}
        onEditDone={handleEditDone}
        onEditError={handleEditError}
      />
    {/if}

    <div class="main-area" class:chapters-open={mobileView === 'chapters'}>
      {#if book.status === 'ready' || book.status === 'lore-ready' || book.status === 'splitting' || book.status === 'generating-lore'}
        <ChapterSidebar bind:this={chapterSidebar} {slug} bind:activeChapterId bind:collapsed={sidebarCollapsed} onChapterSelect={handleChapterSelect} />

        <div class="editor-pane">
          {#if book.status === 'splitting'}
            <div class="lore-banner">
              <div class="spinner-small"></div>
              <span>Splitting into chapters...</span>
            </div>
          {:else if book.status === 'generating-lore'}
            <div class="lore-banner">
              <div class="spinner-small"></div>
              <span>Generating wiki in the background...</span>
            </div>
          {/if}

          {#if diffState}
            <DiffOverlay
              originalContent={diffState.original}
              scratchContent={diffState.scratch}
              onAccept={handleAcceptEdit}
              onReject={handleRejectEdit}
            />
          {:else if content}
            {#key activeChapterId}
              <BookEditor
                bind:this={editorRef}
                {content}
                readonly={!isEditing}
                onContentChange={(md) => { if (isEditing) { currentContent = md; debouncedSave(md); } }}
                onTextSelect={handleTextSelect}
                onScroll={onEditorScroll}
              />
            {/key}
          {:else}
            <div class="status-section">
              <p class="status-message">No content available yet.</p>
            </div>
          {/if}
        </div>
      {:else if book.status === 'pending'}
        <div class="editor-pane">
          <div class="status-section">
            <p class="status-message">Upload a file to convert to markdown.</p>
            <UploadZone {slug} onUploaded={handleUploaded} />
          </div>
        </div>
      {:else if book.status === 'converting'}
        <div class="editor-pane">
          <div class="status-section">
            <div class="conversion-panel">
              <div class="conversion-header">
                <div class="spinner"></div>
                <h3>Converting to markdown</h3>
              </div>

              {#if book.sourceFile}
                <div class="conversion-detail">
                  <span class="detail-label">File</span>
                  <span class="detail-value">{book.sourceFile}</span>
                </div>
              {/if}

              {#if conversionElapsed}
                <div class="conversion-detail">
                  <span class="detail-label">Elapsed</span>
                  <span class="detail-value">{conversionElapsed}</span>
                </div>
              {/if}

              {#if conversionStatus?.jobState}
                <div class="conversion-detail">
                  <span class="detail-label">This book's job</span>
                  <span class="detail-value">{jobStateLabel(conversionStatus.jobState)}</span>
                </div>
              {/if}

              {#if conversionStatus?.hangfire}
                <div class="conversion-jobs">
                  <div class="job-stat">
                    <span class="job-num">{conversionStatus.hangfire.processing}</span>
                    <span class="job-label">processing (all jobs)</span>
                  </div>
                  <div class="job-stat">
                    <span class="job-num">{conversionStatus.hangfire.enqueued}</span>
                    <span class="job-label">queued (all jobs)</span>
                  </div>
                  <div class="job-stat">
                    <span class="job-num">{conversionStatus.hangfire.succeeded}</span>
                    <span class="job-label">done (all jobs)</span>
                  </div>
                  {#if conversionStatus.hangfire.failed > 0}
                    <div class="job-stat failed">
                      <span class="job-num">{conversionStatus.hangfire.failed}</span>
                      <span class="job-label">failed (all jobs)</span>
                    </div>
                  {/if}
                </div>
                {#if conversionStatus.showHangfireLink}
                  <a href="/hangfire" target="_blank" class="hangfire-link">View in Hangfire Dashboard</a>
                {/if}
              {/if}
            </div>
          </div>
        </div>
      {:else if book.status === 'error'}
        <div class="editor-pane">
          {#if content}
            <div class="error-banner">
              <span>⚠️ {book.errorMessage || `Error: ${book.status}`}</span>
              <button class="btn btn-retry" onclick={handleRetry}>Retry</button>
            </div>
            <ChapterSidebar bind:this={chapterSidebar} {slug} bind:activeChapterId bind:collapsed={sidebarCollapsed} onChapterSelect={handleChapterSelect} />
            {#if diffState}
              <DiffOverlay
                originalContent={diffState.original}
                scratchContent={diffState.scratch}
                onAccept={handleAcceptEdit}
                onReject={handleRejectEdit}
              />
            {:else}
              {#key activeChapterId}
                <BookEditor
                  bind:this={editorRef}
                  {content}
                  readonly={!isEditing}
                  onContentChange={(md) => { if (isEditing) { currentContent = md; debouncedSave(md); } }}
                  onTextSelect={handleTextSelect}
                  onScroll={onEditorScroll}
                />
              {/key}
            {/if}
          {:else}
            <div class="status-section">
              <p class="status-message error">
                {book.errorMessage || `Unknown status: ${book.status}`}
              </p>
              <UploadZone {slug} onUploaded={handleUploaded} />
            </div>
          {/if}
        </div>
      {/if}

      {#if showLore}
        <div class="resize-handle" role="separator" aria-orientation="vertical" tabindex="0" onmousedown={startResize('lore')} onkeydown={resizeKeydown('lore')}></div>
        <div class="side-panel wiki-panel" style="width: {loreWidth}px; min-width: {loreWidth}px;">
          <button class="panel-close" onclick={() => setView('write')} aria-label="Close wiki">✕</button>
          <LorePanel bind:this={lorePanel} {slug} />
        </div>
      {/if}

      {#if chatMounted}
        <div class="resize-handle" class:hidden-panel={!showChat} role="separator" aria-orientation="vertical" tabindex="0" onmousedown={startResize('chat')} onkeydown={resizeKeydown('chat')}></div>
        <div class="side-panel" class:hidden-panel={!showChat} style="width: {chatWidth}px; min-width: {chatWidth}px;">
          <ChatPanel {slug} {activeChapterId} onEditDone={handleChatEditDone} onResponseDone={handleResponseDone} onClose={() => setView('write')} visible={showChat} />
        </div>
      {/if}
    </div>

    <nav class="mobile-tabs" aria-label="Book sections">
      <button class:active={mobileView === 'chapters'} onclick={() => setView('chapters')}>
        <Icon name="menu" size={19} /><span class="tab-label">Chapters</span>
      </button>
      <button class:active={mobileView === 'write'} onclick={() => setView('write')}>
        <Icon name="edit" size={19} /><span class="tab-label">Write</span>
      </button>
      <button class:active={mobileView === 'wiki'} onclick={() => setView('wiki')}>
        <Icon name="wiki" size={19} /><span class="tab-label">Wiki</span>
      </button>
      <button class:active={mobileView === 'chat'} onclick={() => setView('chat')}>
        <Icon name="chat" size={19} /><span class="tab-label">Chat</span>
      </button>
    </nav>
  </div>
{/if}

<style>
  .loading-screen, .error-screen {
    display: flex;
    flex-direction: column;
    align-items: center;
    justify-content: center;
    height: 100vh;
    gap: 16px;
    color: var(--text-secondary);
  }

  .error-actions {
    display: flex;
    align-items: center;
    gap: 16px;
  }

  .book-view {
    display: flex;
    flex-direction: column;
    width: 100%;
    height: 100vh;
  }

  .toolbar {
    flex-shrink: 0;
    display: flex;
    align-items: center;
    gap: 12px;
    height: 60px;
    padding: 0 18px;
    border-bottom: 1px solid var(--border);
    background: rgba(251, 247, 240, 0.86);
    backdrop-filter: blur(14px);
    z-index: 15;
  }

  .icon-btn {
    width: 36px;
    height: 36px;
    display: flex;
    align-items: center;
    justify-content: center;
    border-radius: 10px;
    color: var(--text-secondary);
    text-decoration: none;
  }

  .icon-btn:hover {
    background: var(--bg-secondary);
    color: var(--text-primary);
  }

  .crumb {
    flex: 1;
    min-width: 0;
    display: flex;
    align-items: center;
    gap: 6px;
  }

  .crumb-home {
    font-size: 12.5px;
    color: var(--text-muted);
    text-decoration: none;
    white-space: nowrap;
  }

  .crumb-home:hover {
    color: var(--text-primary);
  }

  .crumb-sep {
    display: flex;
    color: var(--text-muted);
  }

  .book-title {
    font-family: var(--font-serif);
    font-size: 19px;
    font-weight: 600;
    background: none;
    border: none;
    padding: 2px 4px;
    margin: 0;
    color: var(--text-primary);
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
    max-width: 48vw;
    text-align: left;
  }

  .book-title:hover {
    background: var(--bg-secondary);
    border-radius: 8px;
  }

  .title-input {
    font-family: var(--font-serif);
    font-size: 19px;
    font-weight: 600;
    min-width: 160px;
    max-width: 48vw;
    background: var(--bg-elevated);
    border: 1px solid var(--accent);
    border-radius: 8px;
    color: var(--text-primary);
    padding: 3px 8px;
  }

  .toolbar-actions {
    display: flex;
    align-items: center;
    gap: 8px;
  }

  .save-pill {
    display: inline-flex;
    align-items: center;
    gap: 5px;
    height: 26px;
    padding: 0 9px;
    border-radius: var(--r-full);
    background: var(--bg-secondary);
    color: var(--text-muted);
    font-size: 10px;
    font-weight: 600;
    letter-spacing: 0.05em;
    text-transform: uppercase;
  }

  .save-pill.dirty {
    background: var(--warning-bg);
    color: var(--warning);
  }

  .save-pill .dot {
    width: 5px;
    height: 5px;
    border-radius: 50%;
    background: currentColor;
    animation: pulse 1.2s ease-in-out infinite;
  }

  @keyframes pulse {
    50% { opacity: 0.35; }
  }

  .btn {
    display: inline-flex;
    align-items: center;
    gap: 6px;
    height: 36px;
    padding: 0 13px;
    border: 1px solid var(--border);
    border-radius: var(--r-full);
    background: var(--bg-elevated);
    color: var(--text-primary);
    font-size: 12.5px;
    font-weight: 500;
    text-decoration: none;
  }

  .btn:hover {
    border-color: var(--border-strong);
  }

  .btn.active {
    background: var(--accent-soft);
    border-color: var(--accent);
    color: var(--accent);
  }

  .btn.icon-only {
    width: 36px;
    padding: 0;
    justify-content: center;
  }

  .main-area {
    flex: 1;
    display: flex;
    overflow: hidden;
    background: var(--bg-secondary);
  }

  .editor-pane {
    flex: 1;
    min-width: 0;
    overflow-y: auto;
    display: flex;
    flex-direction: column;
    background: var(--bg-elevated);
  }

  .status-section {
    display: flex;
    flex-direction: column;
    align-items: center;
    gap: 16px;
    padding: 48px 24px;
  }

  .status-message {
    color: var(--text-secondary);
    font-size: 14px;
    text-align: center;
  }

  .status-message.error {
    color: var(--error);
  }

  .spinner {
    width: 24px;
    height: 24px;
    border: 3px solid var(--border);
    border-top-color: var(--accent);
    border-radius: 50%;
    animation: spin 0.8s linear infinite;
  }

  @keyframes spin {
    to { transform: rotate(360deg); }
  }

  .conversion-panel {
    background: var(--bg-secondary);
    border: 1px solid var(--border);
    border-radius: 12px;
    padding: 24px 32px;
    display: flex;
    flex-direction: column;
    gap: 16px;
    min-width: 320px;
  }

  .conversion-header {
    display: flex;
    align-items: center;
    gap: 12px;
  }

  .conversion-header h3 {
    font-size: 16px;
    font-weight: 600;
    color: var(--text-primary);
    margin: 0;
  }

  .conversion-header .spinner {
    width: 18px;
    height: 18px;
    border-width: 2px;
  }

  .conversion-detail {
    display: flex;
    justify-content: space-between;
    align-items: center;
    padding: 4px 0;
  }

  .detail-label {
    color: var(--text-secondary);
    font-size: 13px;
  }

  .detail-value {
    color: var(--text-primary);
    font-size: 13px;
    font-weight: 500;
  }

  .conversion-jobs {
    display: flex;
    gap: 16px;
    padding: 12px 0;
    border-top: 1px solid var(--border);
    border-bottom: 1px solid var(--border);
  }

  .job-stat {
    display: flex;
    flex-direction: column;
    align-items: center;
    gap: 2px;
  }

  .job-stat.failed .job-num {
    color: var(--error);
  }

  .job-num {
    font-size: 20px;
    font-weight: 700;
    color: var(--accent);
  }

  .job-label {
    font-size: 11px;
    color: var(--text-secondary);
    text-transform: uppercase;
    letter-spacing: 0.5px;
  }

  .hangfire-link {
    color: var(--accent);
    font-size: 12px;
    text-decoration: none;
    text-align: center;
  }

  .hangfire-link:hover {
    text-decoration: underline;
  }

  .resize-handle {
    width: 6px;
    cursor: col-resize;
    background: transparent;
    transition: background 0.15s;
    flex-shrink: 0;
    position: relative;
    z-index: 10;
  }

  .resize-handle::after {
    content: '';
    position: absolute;
    top: 0;
    left: -4px;
    right: -4px;
    bottom: 0;
  }

  .resize-handle:hover,
  .resize-handle:active {
    background: var(--accent);
  }

  .side-panel {
    min-width: 280px;
    max-width: 800px;
    border-left: 1px solid var(--border);
    background: var(--bg-secondary);
    overflow-y: auto;
  }

  .hidden-panel {
    display: none !important;
  }

  .lore-banner {
    display: flex;
    align-items: center;
    gap: 8px;
    padding: 6px 16px;
    background: rgba(56, 139, 253, 0.1);
    border-bottom: 1px solid rgba(56, 139, 253, 0.2);
    color: var(--accent-hover);
    font-size: 12px;
    flex-shrink: 0;
  }

  .spinner-small {
    width: 14px;
    height: 14px;
    border: 2px solid rgba(56, 139, 253, 0.3);
    border-top-color: var(--accent);
    border-radius: 50%;
    animation: spin 0.8s linear infinite;
    flex-shrink: 0;
  }

  .error-banner {
    display: flex;
    align-items: center;
    gap: 12px;
    padding: 8px 16px;
    background: var(--error-bg);
    border-bottom: 1px solid var(--error-bg);
    color: var(--error);
    font-size: 13px;
  }

  .error-banner .btn-retry {
    margin-left: auto;
    padding: 4px 12px;
    background: var(--error-bg);
    border: 1px solid var(--error-bg);
    border-radius: 4px;
    color: var(--error);
    cursor: pointer;
    font-size: 12px;
    white-space: nowrap;
  }

  .error-banner .btn-retry:hover {
    background: var(--error-bg);
  }

  .mobile-tabs {
    display: none;
  }

  .task-banner {
    display: flex;
    align-items: center;
    gap: 8px;
    padding: 6px 16px;
    background: var(--warning-bg);
    border-bottom: 1px solid var(--warning-bg);
    color: var(--warning);
    font-size: 12px;
  }

  @media (max-width: 900px) {
    .book-view {
      position: fixed;
      left: 0;
      right: 0;
      top: 0;
      top: var(--vvt, 0px);
      height: 100vh;
      height: var(--vvh, 100dvh);
    }

    .toolbar {
      height: 54px;
      padding: 0 8px;
      gap: 4px;
    }

    .crumb-home,
    .crumb-sep {
      display: none;
    }

    .save-pill {
      display: none;
    }

    .btn-edit {
      height: 32px;
      padding: 0 11px;
      font-size: 12px;
    }

    .book-title {
      font-size: 17px;
      max-width: 54vw;
      min-width: 0;
    }

    .toolbar-actions {
      flex-wrap: wrap;
      margin-left: auto;
    }

    .btn-wiki,
    .btn-chat {
      display: none;
    }

    :global(.collapsed-toggle) {
      display: none !important;
    }

    .main-area {
      position: relative;
    }

    :global(.main-area > .sidebar) {
      position: absolute;
      top: 0;
      bottom: 0;
      left: 0;
      width: 260px;
      min-width: 260px;
      z-index: 25;
      box-shadow: 8px 0 24px rgba(60, 45, 30, 0.18);
    }

    .main-area.chapters-open > :global(.sidebar) {
      inset: 0;
      width: 100%;
      min-width: 0;
      box-shadow: none;
    }

    :global(.main-area.chapters-open .sidebar-header) {
      padding: 14px 16px;
      font-size: 15px;
    }

    :global(.main-area.chapters-open .chapter-filter) {
      padding: 10px 16px;
    }

    :global(.main-area.chapters-open .chapter-item) {
      padding: 14px 16px;
      font-size: 15px;
    }

    :global(.main-area.chapters-open .chapter-words) {
      font-size: 12px;
    }

    :global(.main-area.chapters-open .delete-btn) {
      width: 32px;
      height: 32px;
      display: flex;
      align-items: center;
      justify-content: center;
      font-size: 15px;
    }

    :global(.main-area.chapters-open .add-chapter) {
      padding: 12px 16px calc(12px + env(safe-area-inset-bottom));
    }

    .mobile-tabs {
      display: flex;
      flex-shrink: 0;
      height: calc(58px + env(safe-area-inset-bottom));
      padding-bottom: env(safe-area-inset-bottom);
      border-top: 1px solid var(--border);
      background: var(--bg-secondary);
      z-index: 60;
    }

    .mobile-tabs button {
      flex: 1;
      display: flex;
      flex-direction: column;
      align-items: center;
      justify-content: center;
      gap: 3px;
      border: none;
      background: none;
      color: var(--text-secondary);
      font-family: inherit;
      cursor: pointer;
      -webkit-tap-highlight-color: transparent;
    }

    .mobile-tabs button.active {
      color: var(--accent);
    }

    .tab-icon {
      font-size: 19px;
      line-height: 1;
    }

    .tab-label {
      font-size: 10px;
      letter-spacing: 0.02em;
    }

    .side-panel {
      position: absolute;
      inset: 0;
      width: 100% !important;
      min-width: 0 !important;
      display: flex;
      flex-direction: column;
      overflow: hidden;
      z-index: 30;
      background: var(--bg-primary);
    }

    .side-panel > :global(*:not(.panel-close)) {
      flex: 1;
      min-height: 0;
    }

    .panel-close {
      display: flex;
      position: absolute;
      top: 12px;
      right: 14px;
      z-index: 5;
      width: 34px;
      height: 34px;
      align-items: center;
      justify-content: center;
      border: 1px solid var(--border);
      border-radius: 9px;
      background: var(--bg-secondary);
      color: var(--text-primary);
      font-size: 15px;
      line-height: 1;
      cursor: pointer;
    }

    .panel-close:hover {
      border-color: var(--accent);
    }

    :global(.wiki-panel .panel-header) {
      padding-right: 56px;
    }

    .resize-handle {
      display: none;
    }

    .editor-pane {
      width: 100%;
    }
  }

</style>
