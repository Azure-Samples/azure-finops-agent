<template>
  <div
    class="chat-view"
    :class="{ 'chat-view--hidden': documentIsHidden }"
    @keydown.esc="closeMobileSidebar"
  >
    <!-- Top bar: menu and the Open source link left (the start page already
         names the product); the build (branch and number, highlighted on
         preview branches) right. -->
    <header class="portal-header">
      <div class="portal-header-left">
        <button
          class="portal-burger"
          ref="menuButton"
          @click="toggleSidebar"
          title="Toggle menu"
          aria-controls="chat-navigation"
          :aria-expanded="sidebarVisible"
        >
          <AppIcon name="menu" size="20" />
        </button>
        <a
          class="portal-trustline-link"
          href="https://github.com/Azure-Samples/azure-finops-agent"
          target="_blank"
          rel="noopener"
          title="View source on GitHub"
        >
          <svg
            width="12"
            height="12"
            viewBox="0 0 24 24"
            fill="currentColor"
            aria-hidden="true"
          >
            <path
              d="M12 .5C5.65.5.5 5.65.5 12c0 5.08 3.29 9.39 7.86 10.91.57.1.78-.25.78-.55 0-.27-.01-.99-.02-1.94-3.2.69-3.87-1.54-3.87-1.54-.52-1.32-1.27-1.67-1.27-1.67-1.04-.71.08-.7.08-.7 1.15.08 1.76 1.18 1.76 1.18 1.02 1.75 2.69 1.25 3.34.96.1-.74.4-1.25.72-1.54-2.55-.29-5.24-1.28-5.24-5.69 0-1.26.45-2.28 1.18-3.09-.12-.29-.51-1.46.11-3.04 0 0 .97-.31 3.18 1.18a11.05 11.05 0 0 1 5.79 0c2.21-1.49 3.18-1.18 3.18-1.18.62 1.58.23 2.75.11 3.04.74.81 1.18 1.83 1.18 3.09 0 4.42-2.69 5.39-5.25 5.68.41.36.78 1.06.78 2.14 0 1.55-.01 2.8-.01 3.18 0 .31.21.66.79.55C20.21 21.39 23.5 17.08 23.5 12 23.5 5.65 18.35.5 12 .5z"
            />
          </svg>
          <span>Open source</span>
        </a>
      </div>
      <div class="portal-header-right">
        <!-- Always in view: the way to tell the maintainers what to fix or
             add. Answers carry their own Feedback button. -->
        <button
          type="button"
          class="portal-feedback"
          title="Report a bug or suggest an improvement"
          @click="openFeedback()"
        >
          <AppIcon name="feedback" size="16" />
          <span class="portal-feedback-long">Have feedback?</span>
          <span class="portal-feedback-short">Feedback</span>
        </button>
        <div
          v-if="buildBranch && buildBranch !== 'main'"
          class="portal-build-badge portal-build-badge--preview"
          :title="`Branch ${buildBranch} · Build ${buildNumber} · ${buildSha}`"
        >
          <span class="portal-build-badge-branch">{{ buildBranch }}</span>
          <span class="portal-build-badge-sep">·</span>
          <span class="portal-build-badge-build">Build {{ buildNumber }}</span>
        </div>
        <div
          v-else-if="buildNumber && buildNumber !== '0'"
          class="portal-build-badge"
          :title="`Branch ${buildBranch || 'main'} · Build ${buildNumber} · ${buildSha}`"
        >
          <span class="portal-build-badge-branch">{{
            buildBranch || "main"
          }}</span>
          <span class="portal-build-badge-sep">·</span>
          <span class="portal-build-badge-build">Build {{ buildNumber }}</span>
        </div>
      </div>
    </header>

    <!-- Auth loading overlay -->
    <div v-if="authLoading" class="auth-overlay">
      <div class="auth-overlay-card">
        <div class="auth-overlay-spinner"></div>
        <p class="auth-overlay-text">
          {{
            authLoading === "github"
              ? "Connecting to GitHub..."
              : "Connecting to Azure..."
          }}
        </p>
        <p class="auth-overlay-sub">
          {{
            authLoading === "github"
              ? "Signing in with GitHub..."
              : azureConnected
                ? "Adding permissions..."
                : "Authenticating with Microsoft Entra ID..."
          }}
        </p>
      </div>
    </div>

    <!-- Main content area -->
    <div class="portal-body">
      <!-- Left sidebar -->
      <aside
        id="chat-navigation"
        class="sidebar"
        :inert="!sidebarVisible"
        :aria-hidden="!sidebarVisible"
        :class="{
          'sidebar--collapsed': !sidebarOpen,
          'sidebar--mobile-open': mobileSidebarOpen,
        }"
      >
        <div class="sidebar-scroll">
          <button
            class="sidebar-new-chat"
            type="button"
            :disabled="clearing"
            @click="startNewChat"
            title="New chat"
          >
            <AppIcon name="squarePen" size="19" />
            <span>New chat</span>
          </button>
          <!-- Scheduled jobs — Entra-only background prompts. On wide screens
               they render in the right rail; on compact screens the Teleport
               is disabled and they stay here, directly below New chat. -->
          <Teleport to="#rail-jobs-slot" defer :disabled="compactLayout">
          <div
            class="sidebar-category sidebar-category--border sidebar-library-section"
          >
            <div class="sidebar-section-heading">
              <button
                v-if="jobs.length"
                class="sidebar-section-toggle sidebar-category-label sidebar-category-label--toggle jobs-header-toggle"
                type="button"
                :aria-expanded="jobsCollapsed ? 'false' : 'true'"
                aria-controls="sidebar-scheduled-jobs"
                @click="toggleJobsPane"
                @keydown.enter.prevent="toggleJobsPane"
                @keydown.space.prevent="toggleJobsPane"
                :title="jobsCollapsed ? 'Expand jobs' : 'Collapse jobs'"
              >
                <div class="sidebar-category-left">
                  <span>Jobs</span>
                  <span class="sidebar-category-subtitle">
                    {{ activeJobsCount }} active<span
                      v-if="attentionJobsCount"
                      class="jobs-attention"
                    >
                      · {{ attentionJobsCount }} failing</span
                    >
                  </span>
                </div>
                <AppIcon
                  name="moreDown"
                  size="16"
                  class="collapse-chevron jobs-chevron"
                  :class="{ 'collapse-chevron--collapsed': jobsCollapsed }"
                />
              </button>
              <span v-else class="sidebar-category-label jobs-header-label"
                >Jobs</span
              >
              <button
                class="sessions-new-btn sidebar-section-action"
                :disabled="!azureConnected || newJobOpen"
                @click="openNewJob"
                :title="
                  azureConnected
                    ? 'Schedule a recurring prompt'
                    : 'Connect Azure to schedule background jobs'
                "
              >
                <AppIcon name="add" size="18" />
                <span>New job</span>
              </button>
            </div>
            <div
              v-if="jobs.length"
              id="sidebar-scheduled-jobs"
              class="collapse-body jobs-scroll"
              :class="{ 'collapse-body--collapsed': jobsCollapsed }"
              role="region"
              aria-label="Scheduled jobs"
            >
              <div
                v-for="j in sortedJobs"
                :key="j.id"
                :class="[
                  'session-row',
                  'job-row',
                  { 'session-row--current': j.sessionId === currentSessionId },
                  { 'job-row--paused': !j.enabled },
                ]"
                @click="openJob(j)"
                :title="jobTooltip(j)"
              >
                <span
                  class="tools-sidebar-status-dot"
                  :class="{
                    'tools-sidebar-status-dot--live': j.running,
                    'job-dot--dead': !j.running && jobNeedsUser(j),
                    'job-dot--alive': !j.running && j.enabled && !jobNeedsUser(j),
                  }"
                  :title="
                    j.running
                      ? 'Running now'
                      : j.enabled
                        ? 'Scheduled — runs ' + formatUntil(j.nextRunUtc, nowTick)
                        : 'Paused'
                  "
                ></span>
                <div class="session-row-main">
                  <span class="session-row-title">{{ j.name }}</span>
                  <span class="session-row-time">
                    <template v-if="j._toggleErr">
                      <span class="job-time--dead">{{ j._toggleErr }}</span>
                    </template>
                    <template v-else-if="j.running">
                      <span class="job-time--running">running now…</span>
                    </template>
                    <template v-else-if="jobOutcomeLabel(j)">
                      <span class="job-time--dead">Last run: {{ jobOutcomeLabel(j) }}</span>
                      · {{ j.enabled ? `next ${formatUntil(j.nextRunUtc, nowTick)}` : "paused" }}
                    </template>
                    <template v-else-if="!j.enabled">
                      <template v-if="j.lastStatus === 'expired'">
                        {{ jobCadenceLabel(j) }} · expired
                      </template>
                      <template v-else-if="j.lastStatus === 'auth_expired'">
                        <span class="job-time--dead">reconnect Azure</span> ·
                        paused
                      </template>
                      <template v-else-if="j.lastStatus === 'action_required'">
                        <span class="job-time--dead">needs your action</span> ·
                        paused
                      </template>
                      <template v-else-if="j.lastRunUtc">
                        {{ jobCadenceLabel(j) }} · paused · ran
                        {{ formatAgo(j.lastRunUtc, nowTick) }}
                      </template>
                      <template v-else
                        >{{ jobCadenceLabel(j) }} · paused</template
                      >
                    </template>
                    <template v-else-if="j.lastStatus === 'auth_expired'">
                      {{ jobCadenceLabel(j) }} ·
                      <span class="job-time--dead">reconnect Azure</span>
                    </template>
                    <template v-else-if="j.lastRunUtc">
                      {{ jobCadenceLabel(j) }} · ran
                      {{ formatAgo(j.lastRunUtc, nowTick) }} · next
                      {{ formatUntil(j.nextRunUtc, nowTick) }}
                    </template>
                    <template v-else>
                      {{ jobCadenceLabel(j) }} · first run
                      {{ formatUntil(j.nextRunUtc, nowTick) }}
                    </template>
                  </span>
                </div>
                <div
                  class="job-actions"
                  @click.stop
                  @keydown.esc.stop="closeJobMenu"
                >
                  <button
                    type="button"
                    class="job-menu-btn"
                    :aria-expanded="openJobMenuId === j.id ? 'true' : 'false'"
                    aria-haspopup="menu"
                    :aria-label="`Actions for ${j.name}`"
                    title="Job actions"
                    @click.stop="toggleJobMenu(j.id, $event)"
                  >
                    <AppIcon name="moreHoriz" size="18" />
                  </button>
                  <Teleport to="body">
                  <div
                    v-if="openJobMenuId === j.id"
                    class="job-menu"
                    role="menu"
                    :aria-label="`Actions for ${j.name}`"
                    :style="jobMenuStyle"
                    @click.stop
                    @keydown.esc.stop="closeJobMenu"
                  >
                    <button
                      type="button"
                      role="menuitem"
                      class="job-menu-item"
                      :disabled="j.running"
                      aria-label="Run job now"
                      @click.stop="closeJobMenu(), runJobNow(j)"
                    >
                      <AppIcon name="playArrow" size="16" />
                      <span>Run now</span>
                    </button>
                    <button
                      type="button"
                      role="menuitem"
                      class="job-menu-item"
                      aria-label="Edit job"
                      @click.stop="closeJobMenu(), editJob(j)"
                    >
                      <AppIcon name="edit" size="16" />
                      <span>Edit</span>
                    </button>
                    <button
                      type="button"
                      role="menuitemcheckbox"
                      class="job-menu-item"
                      :aria-checked="j.enabled ? 'true' : 'false'"
                      aria-label="Toggle schedule"
                      @click.stop="closeJobMenu(), toggleJob(j)"
                    >
                      <AppIcon :name="j.enabled ? 'pause' : 'playArrow'" size="16" />
                      <span>{{ j.enabled ? "Pause" : "Resume" }}</span>
                    </button>
                    <button
                      type="button"
                      role="menuitem"
                      class="job-menu-item job-menu-item--danger"
                      aria-label="Delete job"
                      title="Delete this job (its conversation is kept)"
                      @click.stop="closeJobMenu(), deleteJob(j)"
                    >
                      <AppIcon name="delete" size="16" />
                      <span>Delete</span>
                    </button>
                  </div>
                  </Teleport>
                </div>
              </div>
            </div>
          </div>
          </Teleport>

          <!-- Maturity levels (signed in): each row scores its level, and its
               stars keep the latest score in view. -->
          <template v-if="azureConnected">
            <div
              v-for="cat in scoreCategories"
              :key="'score-' + cat.key"
              class="maturity-card"
              :class="{
                'maturity-card--scored': maturityScores[cat.key],
                'maturity-card--disabled': streaming,
              }"
              role="button"
              tabindex="0"
              :title="cat.scorePrompt"
              @click="!streaming && sendQuestion(cat.scorePrompt)"
              @keydown.enter="!streaming && sendQuestion(cat.scorePrompt)"
            >
              <div class="maturity-card-header">
                <div class="maturity-card-title">
                  <span class="maturity-card-label">{{ cat.label }}</span>
                  <span v-if="cat.subtitle" class="maturity-card-subtitle">{{
                    cat.subtitle
                  }}</span>
                </div>
                <span v-if="maturityScores[cat.key]" class="maturity-card-cta">
                  Re-score
                </span>
              </div>
              <div class="maturity-card-body">
                <!-- Not scored yet: words, because five empty stars read as a
                     score of zero. -->
                <span
                  class="maturity-card-stars"
                  :class="{ 'maturity-card-stars--empty': !maturityScores[cat.key] }"
                  :style="{
                    color: maturityOverall(cat.key) >= 0
                      ? starColor(maturityOverall(cat.key))
                      : 'var(--text-muted)',
                  }"
                  :aria-label="
                    maturityOverall(cat.key) >= 0
                      ? `${maturityOverall(cat.key)} out of 5`
                      : 'Not scored'
                  "
                >
                  <template v-if="maturityOverall(cat.key) >= 0">
                    <AppIcon
                      v-for="(star, starIndex) in maturityStarIcons(
                        maturityOverall(cat.key),
                      )"
                      :key="`${cat.key}-${starIndex}`"
                      :name="star"
                      size="18"
                    />
                  </template>
                  <template v-else>Not scored</template>
                </span>
                <AppIcon
                  v-if="maturityScores[cat.key]"
                  name="moreDown"
                  size="16"
                  class="collapse-chevron maturity-card-chevron"
                  :class="{
                    'collapse-chevron--collapsed':
                      collapsedSections['cm_' + cat.key],
                  }"
                  role="button"
                  tabindex="0"
                  :aria-label="
                    collapsedSections['cm_' + cat.key] ? 'Expand' : 'Collapse'
                  "
                  @click.stop="toggleSection('cm_' + cat.key)"
                  @keydown.enter.stop="toggleSection('cm_' + cat.key)"
                />
              </div>
              <!-- Per-dimension breakdown (only after scoring) -->
              <div
                v-if="maturityScores[cat.key]"
                class="collapse-body"
                :class="{
                  'collapse-body--collapsed':
                    collapsedSections['cm_' + cat.key],
                }"
              >
                <div class="assessment-summary">
                  <div
                    v-for="sc in maturityScores[cat.key]"
                    :key="sc.id"
                    class="assessment-row"
                  >
                    <div class="assessment-label">{{ sc.label }}</div>
                    <div
                      class="assessment-stars"
                      :style="{ color: starColor(sc.score) }"
                    >
                      <span v-if="sc.status === 'notApplicable'">N/A</span>
                      <span v-else-if="sc.status === 'unknown'">Unknown</span>
                      <span v-else class="assessment-star-icons">
                        <AppIcon
                          v-for="(star, starIndex) in maturityStarIcons(sc.score)"
                          :key="`${sc.id}-${starIndex}`"
                          :name="star"
                          size="16"
                        />
                      </span>
                    </div>
                    <button
                      class="assessment-detail-text"
                      type="button"
                      :aria-expanded="
                        expandedMaturityDetails.has(
                          maturityDetailKey(cat.key, sc.id),
                        )
                          ? 'true'
                          : 'false'
                      "
                      @click.stop="toggleMaturityDetail(cat.key, sc.id)"
                      @keydown.enter.stop
                      @keydown.space.stop
                    >
                      <span>{{ sc.detail }}</span>
                    </button>
                  </div>
                </div>
              </div>
            </div>
          </template>

          <!-- Prompts (signed in): every prompt group, one row each, below the
               maturity levels. -->
          <div
            v-if="navigationPromptGroups.length"
            class="sidebar-category sidebar-category--border sidebar-library-section"
          >
            <button
              class="sidebar-section-toggle sidebar-category-label sidebar-category-label--toggle"
              type="button"
              :aria-expanded="promptsCollapsed ? 'false' : 'true'"
              aria-controls="sidebar-prompts"
              @click="togglePane('prompts')"
            >
              <div class="sidebar-category-left">
                <span>Prompts</span>
              </div>
              <AppIcon
                name="moreDown"
                size="16"
                class="collapse-chevron"
                :class="{ 'collapse-chevron--collapsed': promptsCollapsed }"
              />
            </button>
            <div
              id="sidebar-prompts"
              class="collapse-body"
              :class="{ 'collapse-body--collapsed': promptsCollapsed }"
              role="region"
              aria-label="Prompts"
            >
              <div
                v-for="group in navigationPromptGroups"
                :key="group.key"
                class="prompt-group"
              >
                <button
                  type="button"
                  class="prompt-group-toggle"
                  :aria-expanded="openPromptGroups[group.key] ? 'true' : 'false'"
                  :aria-controls="'prompt-group-' + group.key"
                  @click="togglePromptGroup(group.key)"
                >
                  <span class="prompt-group-label">{{ group.label }}</span>
                  <span v-if="group.subtitle" class="prompt-group-subtitle">{{
                    group.subtitle
                  }}</span>
                  <AppIcon
                    name="moreDown"
                    size="16"
                    class="collapse-chevron"
                    :class="{
                      'collapse-chevron--collapsed': !openPromptGroups[group.key],
                    }"
                  />
                </button>
                <div
                  :id="'prompt-group-' + group.key"
                  class="collapse-body"
                  :class="{
                    'collapse-body--collapsed': !openPromptGroups[group.key],
                  }"
                >
                  <button
                    v-for="q in group.prompts"
                    :key="q.label"
                    type="button"
                    class="sidebar-question"
                    :disabled="streaming || clearing"
                    :title="q.prompt"
                    @click="choosePrompt(q)"
                  >
                    <span>{{ q.label }}</span>
                    <span v-if="needsCopilotAccess(q)" class="access-hint">Needs Copilot cost access</span>
                  </button>
                </div>
              </div>
            </div>
          </div>

          <!-- Sessions stay in the right rail on wide screens and in the
               navigation on compact screens, including when empty. -->
          <Teleport to="#rail-chats-slot" defer :disabled="compactLayout">
          <div
            class="sidebar-category sidebar-category--border sidebar-library-section"
          >
            <button
              class="sidebar-section-toggle sidebar-category-label sidebar-category-label--toggle"
              type="button"
              :aria-expanded="sessionsCollapsed ? 'false' : 'true'"
              aria-controls="sidebar-chat-history"
              @click="togglePane('sessions')"
            >
              <div class="sidebar-category-left">
                <span>Sessions</span>
              </div>
              <AppIcon
                name="moreDown"
                size="16"
                class="collapse-chevron"
                :class="{ 'collapse-chevron--collapsed': sessionsCollapsed }"
              />
            </button>
            <div
              id="sidebar-chat-history"
              class="collapse-body sessions-scroll"
              :class="{ 'collapse-body--collapsed': sessionsCollapsed }"
              role="region"
              aria-label="Sessions"
            >
              <div
                v-if="sessionDeleteError"
                class="sessions-delete-error"
                role="alert"
              >
                {{ sessionDeleteError }}
              </div>
              <input
                v-if="chatSessions.length > CHAT_SEARCH_THRESHOLD"
                v-model="chatSearch"
                type="search"
                class="chat-search"
                placeholder="Search chats"
                aria-label="Search chats"
              />
              <p
                v-if="chatSearch.trim() && !chatGroups.length"
                class="chat-search-empty"
              >
                No chats match "{{ chatSearch.trim() }}"
              </p>
              <template v-for="group in chatGroups" :key="group.key">
              <div class="session-group-label">{{ group.label }}</div>
              <div
                v-for="s in group.sessions"
                :key="s.id"
                :class="[
                  'session-row',
                  { 'session-row--current': s.id === currentSessionId },
                  { 'session-row--running': runningSessions.has(s.id) },
                ]"
                @click="selectSidebarSession(s.id)"
                :title="s.summary"
                :data-session-id="s.id"
                :aria-busy="deletingSessions.has(s.id)"
              >
                <span
                  class="tools-sidebar-status-dot"
                  :class="{
                    'tools-sidebar-status-dot--live': runningSessions.has(s.id),
                  }"
                  :aria-label="
                    runningSessions.has(s.id)
                      ? 'Conversation is running'
                      : 'Idle'
                  "
                  :title="
                    runningSessions.has(s.id)
                      ? 'This conversation is still running'
                      : ''
                  "
                ></span>
                <div class="session-row-main">
                  <span class="session-row-title">{{
                    s.summary || "Untitled conversation"
                  }}</span>
                  <span class="session-row-time">{{
                    formatAgo(s.modified)
                  }}</span>
                </div>
                <button
                  class="session-row-delete session-row-delete--conversation"
                  :disabled="
                    runningSessions.has(s.id) || deletingSessions.has(s.id)
                  "
                  @click.stop="deleteSession(s.id)"
                  :title="
                    runningSessions.has(s.id)
                      ? 'Stop this conversation before deleting it'
                      : 'Delete this conversation'
                  "
                  :aria-label="
                    runningSessions.has(s.id)
                      ? 'Conversation is running and cannot be deleted'
                      : deletingSessions.has(s.id)
                        ? 'Deleting conversation'
                        : 'Delete conversation'
                  "
                >
                  <AppIcon name="delete" size="16" />
                </button>
              </div>
              </template>
            </div>
          </div>
          </Teleport>
        </div>

        <!-- Bottom section -->
        <div class="sidebar-footer">
          <!-- Azure connect/status — always shown when not connected -->
          <div v-if="!azureConnected" class="azure-connect">
            <!-- Saved tenants — hidden -->
            <div v-if="false" class="saved-tenants">
              <span class="saved-tenants-label">Your tenants</span>
              <button
                v-for="t in savedTenants"
                :key="t.tenantId"
                class="saved-tenant-btn"
                @click="switchTenant(t.tenantId)"
                :title="t.tenantId"
              >
                <AppIcon name="home" size="11" />
                {{
                  t.displayName ||
                  t.defaultDomain ||
                  t.tenantId.slice(0, 8) + "…"
                }}
              </button>
            </div>
            <button
              v-if="!tenantBoxOpen"
              type="button"
              class="tenant-picker-toggle"
              @click="tenantBoxOpen = true"
            >
              Sign in to another tenant
            </button>
            <div v-else class="tenant-input-area">
              <label class="tenant-input-label" for="azure-tenant-id">
                Tenant ID or domain
              </label>
              <input
                id="azure-tenant-id"
                v-model="tenantId"
                type="text"
                class="tenant-input"
                :class="{
                  'tenant-input--highlight': tenantError && !tenantInvalid,
                  'tenant-input--invalid': tenantInvalid,
                }"
                placeholder="Tenant ID or contoso.onmicrosoft.com"
                :aria-invalid="tenantInvalid ? 'true' : undefined"
                aria-describedby="azure-tenant-help"
                autocomplete="off"
                spellcheck="false"
                @input="tenantInvalid = false"
                @blur="
                  tenantInvalid =
                    Boolean(tenantId.trim()) && !isValidTenantIdentifier(tenantId)
                "
                @keyup.enter="connectAzure"
              />
              <p
                id="azure-tenant-help"
                class="tenant-input-help"
                :class="{ 'tenant-input-help--error': tenantInvalid }"
              >
                {{ tenantInvalid
                  ? "Enter a tenant GUID or a valid domain, or leave it empty."
                  : "Leave empty to use your account's home tenant."
                }}
              </p>
            </div>
            <button
              class="azure-connect-btn"
              :disabled="authLoading === 'azure'"
              @click="connectAzure"
            >
              <span
                v-if="authLoading === 'azure'"
                class="auth-spinner auth-spinner--azure"
              ></span>
              <svg
                v-else
                width="16"
                height="16"
                viewBox="0 0 21 21"
                fill="none"
              >
                <rect width="10" height="10" fill="#f25022" />
                <rect x="11" width="10" height="10" fill="#7fba00" />
                <rect y="11" width="10" height="10" fill="#00a4ef" />
                <rect x="11" y="11" width="10" height="10" fill="#ffb900" />
              </svg>
              {{
                authLoading === "azure"
                  ? "Connecting..."
                  : tenantBoxOpen && tenantId.trim()
                    ? "Connect to " + tenantId.trim()
                    : "Connect Azure"
              }}
            </button>
          </div>
          <div v-else-if="azureConnected" class="azure-status">
            <div class="azure-status-info">
              <svg width="16" height="16" viewBox="0 0 21 21" fill="none">
                <rect width="10" height="10" fill="#f25022" />
                <rect x="11" width="10" height="10" fill="#7fba00" />
                <rect y="11" width="10" height="10" fill="#00a4ef" />
                <rect x="11" y="11" width="10" height="10" fill="#ffb900" />
              </svg>
              <span class="azure-status-text">{{
                azureUserEmail || "Azure Connected"
              }}</span>
              <button
                class="azure-disconnect-btn"
                @click="disconnectAzure"
                title="Disconnect session (keeps Entra ID consent)"
              >
                <AppIcon name="close" size="14" />
              </button>
            </div>
            <!-- Tenant switcher: expands in place exactly like Add scopes below. -->
            <div class="addons-section" v-if="availableTenants.length > 1">
              <button
                class="addons-heading"
                type="button"
                @click="showTenantSwitcher = !showTenantSwitcher"
                :aria-expanded="showTenantSwitcher"
              >
                <AppIcon name="home" size="16" aria-hidden="true" />
                <span class="addons-heading-text">
                  <span class="addons-title">Switch tenant</span>
                  <span class="addons-sub"
                    >· {{ availableTenants.length }} tenants</span
                  >
                </span>
                <AppIcon
                  name="moreDown"
                  size="14"
                  class="addons-heading-chevron"
                  :class="{ open: showTenantSwitcher }"
                  aria-hidden="true"
                />
              </button>
              <div class="addons-body-wrap" :class="{ open: showTenantSwitcher }">
                <div class="addons-body">
                  <div
                    v-for="t in availableTenants"
                    :key="t.tenantId"
                    class="scope-row"
                    :class="{
                      'scope-row--active': t.tenantId === currentTenantId,
                    }"
                  >
                    <button
                      class="scope-row-summary tenant-row"
                      type="button"
                      :disabled="t.tenantId === currentTenantId"
                      :aria-current="
                        t.tenantId === currentTenantId ? 'true' : undefined
                      "
                      @click="switchTenant(t.tenantId)"
                      :title="t.tenantId"
                    >
                      <span
                        v-if="t.tenantId === currentTenantId"
                        class="scope-row-mark"
                      >
                        <AppIcon name="check" size="14" />
                      </span>
                      <span class="scope-row-title">{{
                        t.displayName || t.defaultDomain || t.tenantId
                      }}</span>
                      <span
                        v-if="t.defaultDomain && t.displayName"
                        class="tenant-row-domain"
                        >{{ t.defaultDomain }}</span
                      >
                    </button>
                  </div>
                </div>
              </div>
            </div>
            <!-- Subscriptions the connection reaches: same row as Switch tenant. -->
            <div class="addons-section" v-if="azureSubscriptions.length">
              <button
                class="addons-heading"
                type="button"
                @click="subscriptionsOpen = !subscriptionsOpen"
                :aria-expanded="subscriptionsOpen"
                aria-controls="footer-subscriptions"
              >
                <AppIcon name="barChart" size="16" aria-hidden="true" />
                <span class="addons-heading-text">
                  <span class="addons-title">Subscriptions</span>
                  <span class="addons-sub"
                    >· {{ azureSubscriptions.length }} connected</span
                  >
                </span>
                <AppIcon
                  name="moreDown"
                  size="14"
                  class="addons-heading-chevron"
                  :class="{ open: subscriptionsOpen }"
                  aria-hidden="true"
                />
              </button>
              <div
                id="footer-subscriptions"
                class="addons-body-wrap"
                :class="{ open: subscriptionsOpen }"
              >
                <div class="addons-body footer-subscriptions">
                  <div
                    v-for="sub in azureSubscriptions"
                    :key="sub.id"
                    class="sidebar-sub"
                    :title="
                      sub.name +
                      '\n' +
                      sub.id +
                      (sub.tenantId ? '\nTenant: ' + sub.tenantId : '')
                    "
                  >
                    <span class="sidebar-sub-name">{{ sub.name }}</span>
                    <span class="sidebar-sub-id">{{ sub.id }}</span>
                    <span
                      v-if="tenantNameFor(sub.tenantId)"
                      class="sidebar-sub-tenant"
                      :title="sub.tenantId"
                      >Tenant: {{ tenantNameFor(sub.tenantId) }}</span
                    >
                  </div>
                </div>
              </div>
            </div>
            <!-- Incremental consent: one row per scope, all delegated, separate Entra ID consent each. -->
            <div class="addons-section">
              <button
                class="addons-heading"
                type="button"
                @click="addonsOpen = !addonsOpen"
                :aria-expanded="addonsOpen"
              >
                <AppIcon name="shield" size="16" aria-hidden="true" />
                <span class="addons-heading-text">
                  <span class="addons-title">Add scopes</span>
                </span>
                <AppIcon
                  name="moreDown"
                  size="14"
                  class="addons-heading-chevron"
                  :class="{ open: addonsOpen }"
                  aria-hidden="true"
                />
              </button>

              <div class="addons-body-wrap" :class="{ open: addonsOpen }">
                <div class="addons-body">
                  <p class="addons-group">Read-only</p>
                  <div
                    class="scope-row"
                    :class="{
                      'scope-row--active': licensesEnabled,
                      'scope-row--glow': glowingRow === 0,
                      'scope-row--open': addonRowsOpen[0],
                    }"
                  >
                    <button
                      class="scope-row-summary"
                      type="button"
                      @click="clickScopeRow(0)"
                      title="Show details"
                    >
                      <span v-if="licensesEnabled" class="scope-row-mark">
                        <AppIcon name="check" size="14" />
                      </span>
                      <span class="scope-row-title">License Optimization</span>
                      <span
                        class="scope-row-chevron"
                        @click.stop="addonRowsOpen[0] = !addonRowsOpen[0]"
                        title="Show details"
                      >
                        <AppIcon name="moreDown" size="14" />
                      </span>
                    </button>
                    <div class="scope-row-detail-wrap">
                      <div class="scope-row-detail">
                        <p class="scope-row-desc">
                          Read M365 license inventory &amp; Copilot adoption
                        </p>
                        <div class="scope-row-meta">
                          <span class="scope-badge scope-badge--delegated">
                            <AppIcon name="person" size="13" />
                            Delegated
                          </span>
                          <span class="scope-badge">Microsoft Graph</span>
                        </div>
                        <p class="scope-row-perms">
                          Organization.Read.All · Reports.Read.All
                        </p>
                        <button
                          v-if="!licensesEnabled"
                          class="scope-row-add"
                          @click.stop="
                            startAuth('azure', '/auth/microsoft?tier=licenses')
                          "
                        >
                          Add scope
                        </button>
                        <span v-else class="scope-row-status">
                          <AppIcon name="checkCircle" size="14" />
                          Consented
                        </span>
                      </div>
                    </div>
                  </div>

                  <div
                    class="scope-row"
                    :class="{
                      'scope-row--active': chargebackEnabled,
                      'scope-row--glow': glowingRow === 1,
                      'scope-row--open': addonRowsOpen[1],
                    }"
                  >
                    <button
                      class="scope-row-summary"
                      type="button"
                      @click="clickScopeRow(1)"
                      title="Show details"
                    >
                      <span v-if="chargebackEnabled" class="scope-row-mark">
                        <AppIcon name="check" size="14" />
                      </span>
                      <span class="scope-row-title"
                        >Cost Allocation &amp; Chargeback</span
                      >
                      <span
                        class="scope-row-chevron"
                        @click.stop="addonRowsOpen[1] = !addonRowsOpen[1]"
                        title="Show details"
                      >
                        <AppIcon name="moreDown" size="14" />
                      </span>
                    </button>
                    <div class="scope-row-detail-wrap">
                      <div class="scope-row-detail">
                        <p class="scope-row-desc">
                          Map Azure costs to users, teams &amp; cost centers
                        </p>
                        <div class="scope-row-meta">
                          <span class="scope-badge scope-badge--delegated">
                            <AppIcon name="person" size="13" />
                            Delegated
                          </span>
                          <span class="scope-badge">Microsoft Graph</span>
                        </div>
                        <p class="scope-row-perms">
                          User.Read.All · Group.Read.All
                        </p>
                        <button
                          v-if="!chargebackEnabled"
                          class="scope-row-add"
                          @click.stop="
                            startAuth(
                              'azure',
                              '/auth/microsoft?tier=chargeback',
                            )
                          "
                        >
                          Add scope
                        </button>
                        <span v-else class="scope-row-status">
                          <AppIcon name="checkCircle" size="14" />
                          Consented
                        </span>
                      </div>
                    </div>
                  </div>

                  <div
                    class="scope-row"
                    :class="{
                      'scope-row--active': logAnalyticsEnabled,
                      'scope-row--glow': glowingRow === 2,
                      'scope-row--open': addonRowsOpen[2],
                    }"
                  >
                    <button
                      class="scope-row-summary"
                      type="button"
                      @click="clickScopeRow(2)"
                      title="Show details"
                    >
                      <span v-if="logAnalyticsEnabled" class="scope-row-mark">
                        <AppIcon name="check" size="14" />
                      </span>
                      <span class="scope-row-title"
                        >Log Analytics Deep Dives</span
                      >
                      <span
                        class="scope-row-chevron"
                        @click.stop="addonRowsOpen[2] = !addonRowsOpen[2]"
                        title="Show details"
                      >
                        <AppIcon name="moreDown" size="14" />
                      </span>
                    </button>
                    <div class="scope-row-detail-wrap">
                      <div class="scope-row-detail">
                        <p class="scope-row-desc">
                          Run KQL for unit economics &amp; ingestion cost
                          analysis
                        </p>
                        <div class="scope-row-meta">
                          <span class="scope-badge scope-badge--delegated">
                            <AppIcon name="person" size="13" />
                            Delegated
                          </span>
                          <span class="scope-badge">Log Analytics API</span>
                        </div>
                        <p class="scope-row-perms">Data.Read</p>
                        <button
                          v-if="!logAnalyticsEnabled"
                          class="scope-row-add"
                          @click.stop="
                            startAuth(
                              'azure',
                              '/auth/microsoft?tier=loganalytics',
                            )
                          "
                        >
                          Add scope
                        </button>
                        <span v-else class="scope-row-status">
                          <AppIcon name="checkCircle" size="14" />
                          Consented
                        </span>
                      </div>
                    </div>
                  </div>

                  <div
                    class="scope-row"
                    :class="{
                      'scope-row--active': storageEnabled,
                      'scope-row--glow': glowingRow === 3,
                      'scope-row--open': addonRowsOpen[3],
                    }"
                  >
                    <button
                      class="scope-row-summary"
                      type="button"
                      @click="clickScopeRow(3)"
                      title="Show details"
                    >
                      <span v-if="storageEnabled" class="scope-row-mark">
                        <AppIcon name="check" size="14" />
                      </span>
                      <span class="scope-row-title">Cost Exports</span>
                      <span
                        class="scope-row-chevron"
                        @click.stop="addonRowsOpen[3] = !addonRowsOpen[3]"
                        title="Show details"
                      >
                        <AppIcon name="moreDown" size="14" />
                      </span>
                    </button>
                    <div class="scope-row-detail-wrap">
                      <div class="scope-row-detail">
                        <p class="scope-row-desc">
                          Read Cost Management export files from your Storage
                          Account
                        </p>
                        <div class="scope-row-meta">
                          <span class="scope-badge scope-badge--delegated">
                            <AppIcon name="person" size="13" />
                            Delegated
                          </span>
                          <span class="scope-badge">Azure Storage</span>
                        </div>
                        <p class="scope-row-perms">user_impersonation</p>
                        <button
                          v-if="!storageEnabled"
                          class="scope-row-add"
                          @click.stop="
                            startAuth('azure', '/auth/microsoft?tier=storage')
                          "
                        >
                          Add scope
                        </button>
                        <span v-if="storageEnabled" class="scope-row-status">
                          <AppIcon name="checkCircle" size="14" />
                          Consented
                        </span>
                      </div>
                    </div>
                  </div>

                  <div
                    class="scope-row"
                    :class="{
                      'scope-row--active': copilotCostEnabled,
                      'scope-row--glow': glowingRow === 4,
                      'scope-row--open': addonRowsOpen[4],
                    }"
                  >
                    <button
                      class="scope-row-summary"
                      type="button"
                      @click="clickScopeRow(4)"
                      title="Show details"
                    >
                      <span v-if="copilotCostEnabled" class="scope-row-mark">
                        <AppIcon name="check" size="14" />
                      </span>
                      <span class="scope-row-title">Copilot Cost Management</span>
                      <span
                        class="scope-row-chevron"
                        @click.stop="addonRowsOpen[4] = !addonRowsOpen[4]"
                        title="Show details"
                      >
                        <AppIcon name="moreDown" size="14" />
                      </span>
                    </button>
                    <div class="scope-row-detail-wrap">
                      <div class="scope-row-detail">
                        <p class="scope-row-desc">
                          Read Copilot credit use per user (with names and
                          Copilot licenses), group &amp; service, the spending
                          limits and credit requests
                        </p>
                        <div class="scope-row-meta">
                          <span class="scope-badge scope-badge--delegated">
                            <AppIcon name="person" size="13" />
                            Delegated
                          </span>
                          <span class="scope-badge">Microsoft Graph (beta)</span>
                        </div>
                        <p class="scope-row-perms">
                          User.ReadBasic.All ·
                          LicenseAssignment.Read.All ·
                          Group.ReadBasic.All ·
                          CopilotCostManagement.Read.All ·
                          CopilotCostManagement-UserData.Read.All ·
                          CopilotCostManagement-Policy.Read.All ·
                          CopilotCostManagement-Assignment.Read.All ·
                          CopilotCostManagement-CreditReq.Read.All
                        </p>
                        <button
                          v-if="!copilotCostEnabled"
                          class="scope-row-add"
                          @click.stop="
                            startAuth(
                              'azure',
                              '/auth/microsoft?tier=copilotcost',
                            )
                          "
                        >
                          Add scope
                        </button>
                        <span v-else class="scope-row-status">
                          <AppIcon name="checkCircle" size="14" />
                          Consented
                        </span>
                      </div>
                    </div>
                  </div>

                  <!-- Write scopes: never part of "Grant all remaining add-ons", which grants only read access. -->
                  <p class="addons-group">Changes you approve</p>
                  <div
                    class="scope-row"
                    :class="{
                      'scope-row--active': copilotChangesEnabled,
                      'scope-row--glow': glowingRow === 5,
                      'scope-row--open': addonRowsOpen[5],
                    }"
                  >
                    <button
                      class="scope-row-summary"
                      type="button"
                      @click="clickScopeRow(5)"
                      title="Show details"
                    >
                      <span v-if="copilotChangesEnabled" class="scope-row-mark">
                        <AppIcon name="check" size="14" />
                      </span>
                      <span class="scope-row-title">Copilot Cost Changes</span>
                      <span
                        class="scope-row-chevron"
                        @click.stop="addonRowsOpen[5] = !addonRowsOpen[5]"
                        title="Show details"
                      >
                        <AppIcon name="moreDown" size="14" />
                      </span>
                    </button>
                    <div class="scope-row-detail-wrap">
                      <div class="scope-row-detail">
                        <p class="scope-row-desc">
                          Propose Copilot spending limits and credit request
                          decisions; each runs only after you approve it
                        </p>
                        <div class="scope-row-meta">
                          <span class="scope-badge scope-badge--delegated">
                            <AppIcon name="person" size="13" />
                            Delegated
                          </span>
                          <span class="scope-badge">Microsoft Graph (beta)</span>
                        </div>
                        <p class="scope-row-perms">
                          CopilotCostManagement-Policy.ReadWrite.All ·
                          CopilotCostManagement-Assignment.ReadWrite.All ·
                          CopilotCostManagement-CreditReq.ReadWrite.All
                        </p>
                        <button
                          v-if="!copilotChangesEnabled"
                          class="scope-row-add"
                          @click.stop="
                            startAuth(
                              'azure',
                              '/auth/microsoft?tier=copilotchanges',
                            )
                          "
                        >
                          Add scope
                        </button>
                        <span v-else class="scope-row-status">
                          <AppIcon name="checkCircle" size="14" />
                          Consented
                        </span>
                      </div>
                    </div>
                  </div>

                  <div class="addons-divider"></div>

                  <button
                    v-if="
                      !(
                        licensesEnabled &&
                        chargebackEnabled &&
                        logAnalyticsEnabled &&
                        storageEnabled &&
                        copilotCostEnabled
                      )
                    "
                    class="scope-grant-all"
                    @click="startAuth('azure', '/auth/microsoft?tier=all')"
                    title="Walk through each remaining delegated add-on scope with a separate Microsoft consent screen. Grants apply only to your signed-in user."
                  >
                    <span class="scope-grant-all-icon">
                      <AppIcon name="shield" size="18" />
                    </span>
                    <span class="scope-grant-all-body">
                      <span class="scope-grant-all-title"
                        >Grant all remaining add-ons</span
                      >
                      <span class="scope-grant-all-desc"
                        >Separate user-scoped consent screens · no tenant-wide
                        grant.</span
                      >
                    </span>
                  </button>
                </div>
              </div>

              <!-- HIDDEN — keep UI to email + X disconnect only.
                   Re-enable by removing v-if="false" to bring back the revoke-all button. -->
              <button
                v-if="false"
                class="azure-revoke-btn"
                @click="revokeAllPermissions"
                title="Disconnect and revoke all Entra ID permissions for this app"
              >
                Revoke all permissions
              </button>
            </div>
          </div>
          <!-- GitHub: a sign-in of its own for GitHub's billing API, shown where the deployment offers it. -->
          <div v-if="gitHubConfigured" class="github-connection">
            <button
              v-if="!gitHubConnected"
              class="azure-connect-btn"
              :disabled="authLoading === 'github'"
              @click="connectGitHub"
            >
              <span
                v-if="authLoading === 'github'"
                class="auth-spinner auth-spinner--azure"
              ></span>
              <img
                v-else
                src="/product-icons/github.svg"
                alt=""
                width="16"
                height="16"
              />
              {{ authLoading === "github" ? "Connecting..." : "Connect GitHub" }}
            </button>
            <div
              v-else
              class="azure-status-info"
              :title="gitHubScopes || undefined"
            >
              <img
                src="/product-icons/github.svg"
                alt=""
                width="16"
                height="16"
              />
              <span class="azure-status-text">GitHub: {{ gitHubLogin }}</span>
              <button
                class="azure-disconnect-btn"
                @click="disconnectGitHub"
                title="Disconnect GitHub"
                aria-label="Disconnect GitHub"
              >
                <AppIcon name="close" size="14" />
              </button>
            </div>
          </div>
        </div>
      </aside>

      <button
        v-if="compactLayout && mobileSidebarOpen"
        class="sidebar-backdrop"
        type="button"
        aria-label="Close navigation menu"
        @click="closeMobileSidebar"
      ></button>

      <!-- Center: chat area -->
      <div
        class="chat-main"
        @dragenter="onDragEnter"
        @dragover="onDragOver"
        @dragleave="onDragLeave"
        @drop="onDrop"
      >
        <!-- Messages -->
        <div class="messages" ref="messagesEl">
          <div class="messages-inner">
            <div v-if="messages.length === 0" class="empty-state">
              <div class="hero">
                <h1 class="hero-title">
                  Azure <span class="hero-title-accent">FinOps</span> Agent
                </h1>
                <!-- The products the agent's answers cover, each named beside
                     its official icon. -->
                <div class="hero-products">
                  <ul class="hero-products-list" aria-label="Integrated with">
                    <li
                      v-for="product in HERO_PRODUCTS"
                      :key="product.key"
                      class="hero-product"
                    >
                      <img
                        :src="product.icon"
                        alt=""
                        width="32"
                        height="32"
                      />
                      {{ product.name }}
                    </li>
                  </ul>
                </div>
                <!-- The most asked questions, each one click from an answer.
                     Signed in, the maturity levels sit in the navigation with
                     their scores. -->
                <div class="starters">
                  <div
                    class="starter-columns"
                    :class="{ 'starter-columns--four': startPageSections.length === 4 }"
                  >
                    <section
                      v-for="section in startPageSections"
                      :key="section.key"
                      :id="'starters-' + section.key"
                      class="starters-group"
                      :aria-labelledby="'starters-' + section.key + '-heading'"
                    >
                      <!-- A badge such as Preview shows once, beside the heading
                           of the questions it holds for. -->
                      <div class="starters-heading-row">
                        <h2
                          :id="'starters-' + section.key + '-heading'"
                          class="starters-heading starters-heading--section"
                        >
                          {{ section.label }}
                        </h2>
                        <span v-if="section.badge" class="starter-badge">{{
                          section.badge
                        }}</span>
                        <span
                          v-if="needsCopilotAccess(section.prompts[0])"
                          :id="`access-${section.key}`"
                          class="access-hint"
                        >Needs Copilot cost access</span>
                      </div>
                      <!-- Five questions (phones: the first three, with More
                           showing the rest in place). -->
                      <button
                        v-for="(q, qi) in section.prompts"
                        :key="q.label"
                        type="button"
                        class="starter-question"
                        :class="{
                          'starter-question--wide':
                            !section.expanded && qi >= START_PAGE_PHONE_QUESTIONS,
                        }"
                        :disabled="streaming || clearing"
                        :title="q.prompt"
                        :aria-describedby="needsCopilotAccess(q) ? `access-${section.key}` : undefined"
                        @click="choosePrompt(q)"
                      >
                        <span class="starter-question-label">{{ q.label }}</span>
                      </button>
                      <button
                        v-if="section.expandable"
                        type="button"
                        class="starter-more"
                        :aria-expanded="section.expanded ? 'true' : 'false'"
                        :aria-controls="'starters-' + section.key"
                        @click="toggleStarterSection(section.key)"
                      >
                        {{ section.expanded ? "Fewer questions" : "More questions" }}
                        <AppIcon
                          name="moreDown"
                          size="16"
                          class="starter-more-chevron"
                          :class="{ 'starter-more-chevron--up': section.expanded }"
                        />
                      </button>
                    </section>
                  </div>
                </div>
              </div>
            </div>

            <!-- Message list -->
            <div
              v-for="(msg, i) in messages"
              :key="i"
              :data-msg-index="i"
              class="message-row"
              :class="
                msg.role === 'user'
                  ? 'message-row--user'
                  : msg.role === 'system'
                    ? 'message-row--system'
                    : 'message-row--ai'
              "
            >
              <template v-if="msg.role === 'user'">
                <div class="bubble bubble--user">
                  {{ msg.content }}
                </div>
                <!-- The latest question can go back to the message box to be
                     changed and asked again (the answer stays above it). -->
                <button
                  v-if="i === lastUserIndex && questionEditable"
                  type="button"
                  class="question-edit"
                  :disabled="clearing || !!input.trim()"
                  :title="
                    input.trim()
                      ? 'Clear the message box to edit this question'
                      : 'Put this question back in the message box to change it'
                  "
                  @click="editSavedQuestion(i + 1)"
                >
                  <AppIcon name="edit" size="14" />
                  <span>Edit</span>
                </button>
              </template>
              <TurnFailureNotice
                v-else-if="msg.failure"
                :failure="msg.failure"
                :can-edit="!streaming && !clearing && !input.trim()"
                :show-edit="!currentJob"
                @edit="editSavedQuestion(i)"
              />
              <!-- System notices (resume / busy / recovery) get a distinct muted
                   pill instead of masquerading as AI answers with an avatar. -->
              <div v-else-if="msg.role === 'system'" class="system-notice">
                {{ msg.content }}
              </div>
              <div v-else class="ai-row">
                <div v-if="msg.thinking" class="thinking">
                  <button
                    type="button"
                    class="reasoning-toggle"
                    :aria-expanded="msg.thinkingOpen ? 'true' : 'false'"
                    @click="msg.thinkingOpen = !msg.thinkingOpen"
                  >
                    <AppIcon name="autoAwesome" size="14" />
                    Thinking
                    <AppIcon class="reasoning-chevron" name="moreDown" size="16" />
                  </button>
                  <Transition name="reasoning-collapse">
                    <div
                      v-if="msg.thinkingOpen"
                      class="reasoning-panel reasoning-panel--done"
                    >
                      <div
                        class="reasoning-md"
                        v-html="renderContent(msg.thinking)"
                      ></div>
                    </div>
                  </Transition>
                </div>
                <div class="ai-content">
                  <div
                    v-for="(chart, ci) in msg.charts || []"
                    :key="'chart-' + i + '-' + ci"
                    class="chart-container"
                    :ref="(el) => el && mountChart(el, chart)"
                  ></div>
                  <div
                    class="message-text"
                    v-html="renderContent(msg.content)"
                  ></div>
                  <div v-if="msg.unfinishedScore" class="assessment-incomplete">
                    {{ msg.unfinishedScore }} assessment unfinished. No new score was returned.
                    {{ assessmentGaps(msg.toolCalls) }}
                    <button
                      v-if="i === lastAnswerIndex && !currentJob"
                      type="button"
                      class="answer-action"
                      :disabled="streaming || clearing || !!input.trim()"
                      @click="editSavedQuestion(i, true)"
                    >Review and continue</button>
                  </div>
                  <div v-if="msg.followUp" class="follow-up-buttons">
                    <button
                      v-for="(a, ai) in msg.followUp.actions &&
                      msg.followUp.actions.length
                        ? msg.followUp.actions
                        : [msg.followUp]"
                      :key="ai"
                      class="follow-up-btn"
                      @click="sendQuestion(a.prompt)"
                    >
                      {{ a.label }}
                    </button>
                  </div>
                  <!-- Copy any finished answer; turn the latest into a deck or
                       a script. -->
                  <div
                    v-if="answerCopyable(msg) || answerEvidence(i)"
                    class="answer-actions"
                  >
                    <button
                      v-if="answerCopyable(msg)"
                      type="button"
                      class="answer-action"
                      :title="copiedAnswer === i ? 'Copied' : 'Copy this answer'"
                      @click="copyAnswer(msg, i)"
                    >
                      <AppIcon
                        :name="copiedAnswer === i ? 'check' : 'contentCopy'"
                        size="16"
                      />
                      <span>{{ copiedAnswer === i ? "Copied" : "Copy" }}</span>
                    </button>
                    <template v-if="feedbackAvailable && answerCopyable(msg)">
                      <button
                        v-for="option in ANSWER_RATINGS"
                        :key="option.rating"
                        type="button"
                        class="answer-action answer-action--icon"
                        :aria-pressed="msg.feedback === option.rating ? 'true' : 'false'"
                        :aria-label="option.label"
                        :title="option.label"
                        :disabled="msg.feedbackSaving"
                        @click="rateAnswer(msg, i, option.rating)"
                      >
                        <AppIcon :name="option.icon" size="16" />
                      </button>
                    </template>
                    <button
                      v-if="answerCopyable(msg)"
                      type="button"
                      class="answer-action"
                      :class="{ 'answer-action--invite': msg.feedback === 'down' }"
                      title="Tell the maintainers what was good or wrong in this answer"
                      @click="openAnswerFeedback(msg, i)"
                    >
                      <AppIcon name="feedback" size="16" />
                      <span>{{
                        msg.feedback === "down"
                          ? "Tell us what went wrong"
                          : "Feedback"
                      }}</span>
                    </button>
                    <button
                      v-if="answerEvidence(i)"
                      type="button"
                      class="answer-action answer-evidence"
                      :class="{ 'answer-evidence--notice': answerEvidence(i).summary.coverage || answerEvidence(i).summary.failed }"
                      :title="`Show the ${answerEvidence(i).summary.total} ${answerEvidence(i).summary.total === 1 ? 'call' : 'calls'} behind this answer`"
                      @click="openEvidence(i, $event)"
                    >
                      <AppIcon name="panelRight" size="16" />
                      <span>
                        <template v-if="answerEvidence(i).summary.coverage">
                          {{ answerEvidence(i).summary.coverage }} ·
                        </template>
                        {{ answerEvidence(i).summary.total }}
                        {{ answerEvidence(i).summary.total === 1 ? "call" : "calls"
                        }}<template v-if="answerEvidence(i).summary.failed">
                          · {{ answerEvidence(i).summary.failed }} failed</template
                        ></span
                      >
                    </button>
                    <template
                      v-if="i === lastAnswerIndex && answerActionsAvailable"
                    >
                      <button
                        type="button"
                        class="answer-action"
                        :disabled="streaming || clearing"
                        title="Build a short HTML deck from this conversation"
                        @click="requestPresentation()"
                      >
                        <AppIcon name="slideshow" size="16" />
                        <span>Make a deck</span>
                      </button>
                      <button
                        type="button"
                        class="answer-action"
                        :disabled="streaming || clearing"
                        title="Write an Azure CLI script for the recommendations in this conversation"
                        @click="requestScript()"
                      >
                        <AppIcon name="code" size="16" />
                        <span>Write a script</span>
                      </button>
                    </template>
                  </div>
                  <GeneratedFile
                    v-for="file in msg.artifacts"
                    :key="file.fileId"
                    :file="file"
                    :superseded="isSuperseded(file, msg.artifacts)"
                    :now="nowTick"
                    @preview="openDeckPreview"
                    @download="trackFileAction('download')"
                  />
                </div>
              </div>
            </div>

            <!-- Single transient status pill — lives OUTSIDE the transcript.
                 All recovery/poll mechanisms write ONE ref (sessionNotice), so
                 pills can never stack, stick, or survive into the transcript. -->
            <div
              v-if="sessionNotice"
              class="message-row message-row--system"
              :style="
                sessionNotice.progress ? { animation: 'none' } : undefined
              "
            >
              <RequestProgressCard
                v-if="sessionNotice.progress"
                :progress="progressView(sessionNotice.progress)"
                :paused="documentIsHidden"
              />
              <div
                v-else-if="noticeActivity"
                class="session-notice session-notice--activity"
              >
                <ActivityIndicator
                  wrap
                  :label="noticeActivity.label"
                  :detail="noticeActivity.detail"
                  :paused="documentIsHidden"
                />
              </div>
              <div v-else class="system-notice session-notice">
                {{ stripNoticeIcon(sessionNoticeText) }}
              </div>
            </div>
            <div
              v-if="activeConsentActions.length"
              class="message-row message-row--system"
            >
              <div class="system-notice consent-actions">
                <span v-if="activeConsentActions.some(a => consentActionKey(a.href) === 'base')">
                  Sign-in starts a separate chat. Copy your question first, or attach a cost or usage export here instead.
                </span>
                <a
                  v-for="action in activeConsentActions"
                  :key="action.href"
                  :href="consentHref(action.href)"
                  class="html-deck-card-btn"
                  @click="followConsentAction(action.href)"
                  >{{ action.label }}</a
                >
              </div>
            </div>
            <div
              v-for="change in activeChanges"
              :key="change.requestId"
              class="change-review"
            >
              <details :open="change.status === 'awaitingApproval'">
                <summary>
                  {{ change.method }} change: {{ changeStatusLabel(change) }}
                </summary>
                <p class="change-review-summary">{{ describeChange(change) }}</p>
                <div class="change-review-target">{{ change.target }}</div>
                <div v-if="change.ifMatch" class="change-review-target">
                  If-Match: {{ change.ifMatch }}
                </div>
                <pre>{{ change.body || "No request body" }}</pre>
                <template v-if="change.status === 'awaitingApproval'">
                  <label
                    ><input
                      v-model="change.acknowledged"
                      type="checkbox"
                      :disabled="streaming"
                    />
                    I reviewed this change and its potential charges</label
                  >
                  <div class="change-review-actions">
                    <button
                      type="button"
                      class="html-deck-card-btn"
                      :disabled="!change.acknowledged || streaming"
                      @click="reviewChange(change, true)"
                    >
                      Approve change
                    </button>
                    <button
                      type="button"
                      class="html-deck-card-btn html-deck-card-btn--preview"
                      :disabled="streaming"
                      @click="reviewChange(change, false)"
                    >
                      Reject
                    </button>
                  </div>
                </template>
              </details>
            </div>

            <!-- Live reply: the streamed answer plus one activity row saying
                 what the agent is doing right now. -->
            <div
              v-if="
                streaming &&
                (!streamFailure || streamBuffer || streamCharts.length)
              "
              class="message-row message-row--ai"
            >
              <div class="ai-row ai-row--live">
                <div v-if="streamReasoning" class="thinking">
                  <button
                    type="button"
                    class="reasoning-toggle"
                    :aria-expanded="reasoningOpen ? 'true' : 'false'"
                    @click="reasoningOpen = !reasoningOpen"
                  >
                    <AppIcon name="autoAwesome" size="14" />
                    Thinking
                    <AppIcon class="reasoning-chevron" name="moreDown" size="16" />
                  </button>
                  <Transition name="reasoning-collapse">
                    <div v-if="reasoningOpen" class="reasoning-panel">
                      <div
                        class="reasoning-md"
                        v-html="renderContent(streamReasoning)"
                      ></div>
                    </div>
                  </Transition>
                </div>
                <div
                  v-if="streamCharts.length || streamBuffer || streamArtifacts.length"
                  class="ai-content"
                >
                  <div
                    v-for="(chart, ci) in streamCharts"
                    :key="'stream-chart-' + ci"
                    class="chart-container"
                    :ref="(el) => el && mountChart(el, chart)"
                  ></div>
                  <div
                    v-if="streamBuffer"
                    class="message-text"
                    v-html="renderContent(streamBuffer)"
                  ></div>
                  <GeneratedFile
                    v-for="file in streamArtifacts"
                    :key="file.fileId"
                    :file="file"
                    :superseded="isSuperseded(file, streamArtifacts)"
                    :now="nowTick"
                    @preview="openDeckPreview"
                    @download="trackFileAction('download')"
                  />
                </div>
                <ActivityIndicator
                  v-if="showStreamActivity"
                  class="stream-activity"
                  :label="streamActivityLabel"
                  :detail="billingProgress"
                  :elapsed="liveTurnElapsed"
                  :paused="documentIsHidden"
                />
                <TurnFailureNotice
                  v-if="streaming && streamFailure"
                  :failure="streamFailure"
                  :show-edit="false"
                />
              </div>
            </div>
          </div>
        </div>

        <!-- Floating "jump to latest" — shown while auto-follow is paused
             because the user scrolled up. Zero-height anchor keeps it glued
             to the bottom edge of the messages viewport. -->
        <div class="jump-latest-anchor">
          <!-- Plain v-show (no Transition): leave animations hang in hidden
               or timer-throttled views, leaving a ghost pill on screen. -->
          <button
            v-show="(answerReady || !stickToBottom) && messages.length > 0"
            class="jump-latest"
            title="Jump to the latest message"
            @click="viewLatest"
          >
            <AppIcon name="arrowDownward" size="13" />
            {{ answerReady ? "Answer ready · View" : streaming ? "New activity" : "Latest" }}
          </button>
        </div>

        <div
          v-if="accessCard || tenantError || gitHubError || consentReturn"
          class="access-notice"
          :class="{ 'access-notice--error': tenantError || gitHubError }"
          @keydown.esc="dismissAccess"
        >
          <div role="status">
            <strong v-if="accessCard">{{ accessCard.label }}</strong>
            <p v-if="gitHubError">GitHub sign-in did not finish. Try again from the navigation menu.</p>
            <p v-else-if="tenantError && azureConnected">
              The extra access was not granted. Azure is still connected. Retry under Add scopes or check with your administrator.
            </p>
            <p v-else-if="tenantError">
              Sign-in did not finish. Check your account and tenant, then try Connect Azure in the navigation menu.
            </p>
            <p v-else-if="consentReturn?.tier === 'base'">Azure is connected. Enter your question here. Nothing from your signed-out chat was transferred.</p>
            <p v-else-if="consentReturn">Access is ready. Nothing was sent automatically.</p>
            <p v-if="accessCard && !copilotCostEnabled">
              This question needs read access to Microsoft 365 Copilot usage and policies. Your administrator may need to approve.
            </p>
          </div>
          <div class="access-actions">
            <a
              v-if="accessCard && !copilotCostEnabled"
              :href="consentActionHref('copilotcost')"
              class="html-deck-card-btn"
              @click="trackConnectClick(consentActionHref('copilotcost'), 'starter', accessCard.label)"
            >Grant Copilot cost access</a>
            <button
              v-if="accessCard?.azureOnlyPrompt && !copilotCostEnabled"
              type="button"
              class="follow-up-btn"
              :disabled="streaming || clearing || !!input.trim()"
              @click="sendQuestion(accessCard.azureOnlyPrompt)"
            >Show Azure costs only</button>
            <button
              v-if="resumableQuestion"
              type="button"
              class="follow-up-btn"
              :disabled="streaming || clearing || !!input.trim()"
              @click="reviewAfterConsent"
            >Review question</button>
            <button type="button" class="answer-action" @click="dismissAccess">Dismiss</button>
          </div>
        </div>

        <!-- Drag-drop overlay -->
        <div
          v-if="dragActive"
          class="drop-overlay"
          @dragenter.prevent
          @dragover.prevent
          @dragleave.prevent="onDragLeave"
          @drop.prevent.stop="onDrop"
        >
          <div class="drop-overlay-card">
            <AppIcon name="uploadFile" size="48" />
            <div class="drop-overlay-title">Drop to attach</div>
            <div class="drop-overlay-sub">
              CSV · TSV · JSON · TXT · XLSX · PDF · Parquet (≤ 100 MB) · PNG/JPG
              screenshots (≤ 20 MB)
            </div>
          </div>
        </div>

        <!-- Input bar -->
        <div class="input-area">
          <details v-if="chatFiles.length" :key="currentSessionId" ref="fileIndex" class="file-index">
            <summary>Files in this chat ({{ chatFiles.length }})</summary>
            <button
              v-for="file in chatFiles"
              :key="file.fileId"
              type="button"
              class="answer-action"
              @click="showOriginalFile(file)"
            >
              {{ file.fileName }}
              <span v-if="file.expired || Date.parse(file.expiresUtc) <= nowTick"> · Expired</span>
              <span v-else-if="file.replacesFileId"> · Corrected version</span>
            </button>
          </details>
          <div v-if="pricingSetupOpen && !currentJob" class="pricing-intake" @keydown.esc="pricingSetupOpen = false">
            <div id="pricing-input-help">
              <strong>Price my own setup</strong>
              <p>Enter each service, size or tier, region and storage capacity if needed. Override any default below.</p>
              <p>{{ setupDefaults }}</p>
            </div>
            <div class="access-actions">
              <button type="button" class="follow-up-btn" :disabled="!!input.trim()" @click="useSetupExample">Use editable example</button>
              <button type="button" class="answer-action" @click="pricingSetupOpen = false">Cancel pricing</button>
            </div>
          </div>
          <!-- Job conversation: a RUN LOG, not a chat. Free typing would muddle
               the run history, silently steer future runs, and race the
               scheduler on short cadences — so the composer is replaced by
               purpose-built actions. Editing the job's prompt is the explicit
               way to steer it. -->
          <div v-if="currentJob" class="job-context-bar">
            <span class="job-context-label">
              <AppIcon name="settings" size="16" /> {{ currentJob.name }} ·
              {{
                currentJob.running
                  ? "running now…"
                  : currentJob.enabled
                    ? `next ${formatUntil(currentJob.nextRunUtc, nowTick)}`
                    : "paused"
              }}
            </span>
            <span class="job-context-actions">
              <button
                class="job-context-btn"
                :disabled="streaming || clearing"
                @click="askJobQuick('deck')"
                title="Build an executive HTML deck from this job's run history"
              >
                <AppIcon name="barChart" size="16" /> Build deck
              </button>
              <button
                class="job-context-btn"
                :disabled="streaming || clearing"
                @click="askJobQuick('summary')"
                title="Summarize the trend across all runs so far"
              >
                <AppIcon name="autoAwesome" size="16" /> Summarize runs
              </button>
              <button
                class="job-context-btn"
                @click="editJob(currentJob)"
                title="Change what this job does each run"
              >
                <AppIcon name="edit" size="16" /> Edit job
              </button>
            </span>
            <span class="job-context-hint"
              >this is the job's run log — it updates automatically</span
            >
          </div>
          <!-- (Removed) Analyze CTA above input — replaced by the Analyze button inside the input bar. -->

          <div
            v-if="!currentJob"
            class="input-wrapper"
            :class="{ 'input-wrapper--disabled': false }"
          >
            <!-- Attachment chips -->
            <div v-if="attachments.length" class="attachment-chips">
              <div
                v-for="att in attachments"
                :key="att.uid"
                class="attachment-chip"
                :class="{
                  'attachment-chip--err': att.error,
                  'attachment-chip--up': att.uploading,
                }"
                :title="
                  att.error || `${att.kind} · ${formatBytes(att.sizeBytes)}`
                "
              >
                <img
                  v-if="att.thumbUrl"
                  :src="att.thumbUrl"
                  class="attachment-chip-thumb"
                  alt=""
                />
                <AppIcon v-else name="file" size="14" />
                <span class="attachment-chip-name">{{ att.fileName }}</span>
                <span v-if="att.uploading" class="attachment-chip-meta"
                  >uploading…</span
                >
                <span v-else-if="att.error" class="attachment-chip-meta"
                  >failed</span
                >
                <span v-else class="attachment-chip-meta">{{
                  formatBytes(att.sizeBytes)
                }}</span>
                <button
                  class="attachment-chip-x"
                  @click="removeAttachment(att)"
                  title="Remove"
                >
                  <AppIcon name="close" size="14" />
                </button>
              </div>
            </div>

            <!-- One-click Analyze removed from here — now sits above input wrapper -->

            <textarea
              ref="inputEl"
              v-model="input"
              rows="1"
              @keydown.enter.exact.prevent="send(pricingSetupOpen)"
              @keydown.esc="pricingSetupOpen = false"
              :aria-describedby="pricingSetupOpen ? 'pricing-input-help' : undefined"
              @input="autoGrowInput"
              @paste="onPaste"
              :placeholder="
                pricingSetupOpen ? 'Service, size or tier, and region' : azureConnected
                  ? 'Ask about your Azure, AI and Copilot costs'
                  : 'Ask a FinOps or Azure pricing question'
              "
              class="input-field"
              :disabled="!user"
            ></textarea>
            <div class="input-bottom-bar">
              <div class="input-bottom-left">
                <input
                  ref="fileInputEl"
                  type="file"
                  multiple
                  accept=".csv,.tsv,.json,.txt,.log,.md,.xlsx,.xls,.pdf,.parquet,.png,.jpg,.jpeg,.gif,.webp"
                  style="display: none"
                  @change="onFilePicked"
                />
                <button
                  class="input-action-btn"
                  :disabled="streaming || clearing"
                  @click="openFilePicker"
                  title="Attach file (CSV, JSON, TXT, XLSX, PDF, Parquet, PNG/JPG screenshots — or paste an image)"
                >
                  <AppIcon name="attachFile" size="16" />
                  <span>Attach</span>
                </button>
                <button
                  v-if="attachments.length > 0"
                  class="input-action-btn"
                  :disabled="streaming || clearing || hasPendingUploads"
                  @click="requestAnalyze()"
                  title="Find biggest cost waste and recommend actions"
                >
                  <AppIcon name="search" size="16" />
                  <span>Analyze</span>
                </button>
              </div>
              <div class="input-bottom-right">
                <button
                  v-if="streaming || serverTurnStoppable"
                  class="action-btn action-btn--stop"
                  :disabled="
                    !streaming && stoppingServerTurn === currentSessionId
                  "
                  aria-label="Stop generating"
                  title="Stop generating"
                  @click="stopGeneration"
                >
                  <AppIcon name="stop" size="16" />
                </button>
                <button
                  v-else
                  class="action-btn"
                  :class="
                    input.trim() && !hasPendingUploads
                      ? 'action-btn--active'
                      : 'action-btn--disabled'
                  "
                  :disabled="!input.trim() || hasPendingUploads"
                  aria-label="Send message"
                  title="Send message"
                  @click="send(pricingSetupOpen)"
                >
                  <AppIcon name="arrowUpward" size="18" />
                </button>
              </div>
            </div>
          </div>
          <p v-if="!currentJob" class="input-notice">
            AI-generated answers can be wrong. Check important figures.
            <button
              type="button"
              class="input-notice-link"
              @click="openFeedback()"
            >
              Have feedback?
            </button>
          </p>
        </div>
      </div>

      <!-- Right rail: Scheduled jobs and Chats (teleported in on wide
           screens), then Agent activity for the current conversation. On
           phones the rail is hidden unless an answer's call count opens its
           activity as a sheet over the chat. -->
      <button
        v-if="evidenceOverlayOpen"
        type="button"
        class="tools-sidebar-backdrop"
        aria-label="Close agent activity"
        @click="closeAgentRail"
      ></button>
      <aside
        class="tools-sidebar"
        :class="{
          'tools-sidebar--open': railOpen,
          'tools-sidebar--overlay': evidenceOverlayOpen,
        }"
        aria-label="Sessions, jobs and agent activity"
        @keydown.esc="evidenceOverlayOpen && closeAgentRail()"
      >
        <div
          class="tools-sidebar-nav tools-sidebar-nav--split"
        >
          <div id="rail-chats-slot" class="rail-slot rail-slot--sessions"></div>
          <div id="rail-jobs-slot" class="rail-slot rail-slot--jobs"></div>
        </div>
        <div
          class="tools-sidebar-pane tools-sidebar-pane--agent"
        >
          <div class="tools-sidebar-header">
            <div class="tools-sidebar-header-text">
              <span class="tools-sidebar-title">Agent activity</span>
              <span v-if="agentStatus" class="tools-sidebar-status">
                <span
                  class="tools-sidebar-status-dot"
                  :class="{ 'tools-sidebar-status-dot--live': streaming }"
                ></span>
                <span class="tools-sidebar-status-text">{{ agentStatus }}</span>
              </span>
            </div>
            <span class="st-count">{{ allToolCalls.length }}</span>
            <button
              v-if="evidenceOverlayOpen"
              ref="agentRailCloseButton"
              type="button"
              class="tools-sidebar-close"
              title="Hide agent activity"
              aria-label="Hide agent activity"
              @click="closeAgentRail"
            >
              <AppIcon name="close" size="18" />
            </button>
          </div>
          <div class="tools-sidebar-scroll">
            <section
              v-for="group in toolGroups"
              :key="group.key"
              class="st-group"
              :data-group-key="group.key"
              :class="{
                'st-group--open': isToolGroupOpen(group),
                'st-group--running': group.summary.running,
              }"
            >
              <button
                type="button"
                class="st-group-head"
                :aria-expanded="isToolGroupOpen(group) ? 'true' : 'false'"
                :title="group.question || 'Earlier activity'"
                @click="toggleToolGroup(group)"
              >
                <span class="st-group-q">{{
                  group.number ? `Q${group.number}` : "…"
                }}</span>
                <span class="st-group-text">{{
                  group.question || "Earlier activity"
                }}</span>
                <AppIcon class="st-group-chevron" name="moreDown" size="16" />
                <span class="st-group-meta">
                  <span
                    >{{ group.summary.total }}
                    {{ group.summary.total === 1 ? "call" : "calls" }}</span
                  >
                  <span v-if="group.summary.failed" class="st-group-failed"
                    >· {{ group.summary.failed }} failed</span
                  >
                  <span v-if="group.summary.coverage">· {{ group.summary.coverage }}</span>
                  <span v-if="group.summary.running" class="st-group-live"
                    >· running</span
                  >
                </span>
                <span
                  v-if="group.summary.kinds.length"
                  class="st-group-kinds"
                >
                  <span
                    v-for="kind in group.summary.kinds.slice(0, 4)"
                    :key="kind.label"
                    class="st-kind"
                    >{{ kind.label }} <b>{{ kind.count }}</b></span
                  >
                  <span
                    v-if="group.summary.kinds.length > 4"
                    class="st-kind"
                    >+{{ group.summary.kinds.length - 4 }}</span
                  >
                </span>
              </button>
              <div v-show="isToolGroupOpen(group)" class="st-group-body">
            <template v-for="tc in group.calls" :key="tc._uid">
              <!-- Ghost cooling-down row: animated, expand-to-detail, ephemeral -->
              <div
                v-if="tc._isCooler"
                :class="[
                  'st-row',
                  'st-row--cooler',
                  { 'st-row--cooler-open': tc.expanded },
                ]"
                @click.stop="tc.expanded = !tc.expanded"
                style="animation: none; transition: none"
                :title="progressView(tc).detail"
                role="button"
                tabindex="0"
                :aria-label="progressView(tc).title"
                :aria-expanded="tc.expanded"
                @keydown.enter.prevent="tc.expanded = !tc.expanded"
                @keydown.space.prevent="tc.expanded = !tc.expanded"
              >
                <AppIcon
                  class="st-icon st-icon--cooler"
                  :name="progressView(tc).phase === 'stopped' ? 'stop' : 'schedule'"
                  size="16"
                />
                <span class="st-name">{{ progressView(tc).title }}</span>
                <span class="st-time">{{ progressView(tc).sidebarLabel }}</span>
                <div v-show="tc.expanded" class="st-cooler-detail" @click.stop>
                  <div class="st-cooler-row">
                    <strong>Tool:</strong> {{ tc.tool }}
                  </div>
                  <div class="st-cooler-row">
                    <strong>Status:</strong> {{ progressView(tc).badge }}
                  </div>
                  <div class="st-cooler-row">
                    <strong>Attempt:</strong>
                    {{
                      tc.attempt > 0
                        ? tc.attempt
                        : "Waiting for an earlier cooldown"
                    }}
                  </div>
                  <div class="st-cooler-row">
                    {{ progressView(tc).detail }}
                  </div>
                  <div class="st-cooler-row st-cooler-url">
                    <strong>URL:</strong> <code>{{ tc.url }}</code>
                  </div>
                </div>
              </div>
              <!-- Normal tool row -->
              <div
                v-else
                :class="[
                  'st-row',
                  { 'st-row--running': !tc.done, 'st-row--clickable': tc.done },
                ]"
                @click.stop="
                  tc.done && (hoveredTool = hoveredTool === tc ? null : tc)
                "
                :role="tc.done ? 'button' : undefined"
                :tabindex="tc.done ? 0 : undefined"
                @keydown.enter.prevent="$event.currentTarget.click()"
                @keydown.space.prevent="$event.currentTarget.click()"
              >
                <AppIcon
                  v-if="!tc.done"
                  class="st-icon st-icon--spin"
                  name="refresh"
                  size="16"
                />
                <AppIcon
                  v-else-if="['complete', 'recovered', 'absent'].includes(tc.coverage.state)"
                  class="st-icon st-icon--ok"
                  name="checkCircle"
                  size="16"
                />
                <AppIcon
                  v-else-if="!['failed', 'throttled'].includes(tc.coverage.state)"
                  class="st-icon st-icon--notice"
                  :name="tc.coverage.state === 'pending' ? 'schedule' : 'error'"
                  size="16"
                />
                <AppIcon
                  v-else
                  class="st-icon st-icon--fail"
                  name="error"
                  size="16"
                />
                <span class="st-name">{{ friendlyToolLabel(tc) }}</span>
                <span v-if="tc.done" class="st-time">{{
                  formatDuration(tc.durationMs)
                }}</span>
              </div>
            </template>
              </div>
            </section>
          </div>
        </div>
      </aside>
    </div>
    <!-- end portal-body -->

    <!-- The preview is a static, vertically scrollable copy with scripts and
          external resources removed. Its opaque sandbox origin cannot access
          the app's cookies, storage, DOM, or authenticated APIs. -->
    <Teleport to="body">
      <div
        v-if="deckPreview"
        ref="deckPreviewOverlayEl"
        class="deck-preview-overlay"
        role="dialog"
        aria-modal="true"
        aria-label="Generated presentation preview"
        tabindex="-1"
        @click.self="closeDeckPreview"
        @keydown.esc="closeDeckPreview"
      >
        <div class="deck-preview-modal">
          <div class="deck-preview-header">
            <div>
              <div class="deck-preview-title">Document preview</div>
              <div class="deck-preview-filename">
                {{ deckPreview.fileName || "Generated presentation" }}
              </div>
            </div>
            <button
              type="button"
              class="deck-preview-close"
              aria-label="Close preview"
              @click="closeDeckPreview"
            >
              <AppIcon name="close" size="20" />
            </button>
          </div>
          <div class="deck-preview-body">
            <div v-if="deckPreviewLoading" class="deck-preview-status">
              Loading preview…
            </div>
            <div
              v-else-if="deckPreviewError"
              class="deck-preview-status deck-preview-status--error"
            >
              {{ deckPreviewError }}
            </div>
            <iframe
              v-else
              class="deck-preview-frame"
              :srcdoc="deckPreviewHtml"
              sandbox=""
              referrerpolicy="no-referrer"
              title="Generated presentation"
            ></iframe>
          </div>
        </div>
      </div>
    </Teleport>

    <!-- Tool popover -->
    <Teleport to="body">
      <div v-if="hoveredTool" class="tool-popover" @click.stop>
        <div class="tool-popover-header">
          <span class="tool-popover-name">{{
            friendlyToolLabel(hoveredTool)
          }}</span>
          <span class="tool-popover-time">{{
            formatDuration(hoveredTool.durationMs)
          }}</span>
          <button
            class="tool-popover-close"
            aria-label="Close tool details"
            @click="hoveredTool = null"
          >
            <AppIcon name="close" size="18" />
          </button>
        </div>
        <div class="tool-popover-body">
          <div v-if="hoveredTool.args" class="tool-popover-section">
            <div class="tool-popover-label">INPUT</div>
            <pre
              class="tool-popover-pre hljs"
            ><code class="language-json" v-html="highlightJson(hoveredTool.args)"></code></pre>
          </div>
          <div v-if="hoveredTool.result" class="tool-popover-section">
            <div class="tool-popover-label">RESPONSE</div>
            <pre
              class="tool-popover-pre hljs"
            ><code class="language-json" v-html="highlightJson(truncate(hoveredTool.result, 4000))"></code></pre>
          </div>
          <div v-if="hoveredTool.error" class="tool-popover-section">
            <div class="tool-popover-label">ERROR</div>
            <pre class="tool-popover-pre tool-popover-pre--error">{{
              hoveredTool.error
            }}</pre>
          </div>
        </div>
      </div>
    </Teleport>

    <!-- New scheduled job — centered modal sheet, above everything -->
    <Teleport to="body">
      <div
        v-if="newJobOpen"
        class="job-modal-overlay"
        @click.self="closeJobModal"
        @keydown.esc="closeJobModal"
      >
        <div
          class="job-modal"
          role="dialog"
          aria-modal="true"
          :aria-label="
            editingJobId ? 'Edit scheduled job' : 'Schedule a background job'
          "
        >
          <div class="job-modal-header">
            <div class="job-modal-heading">
              <div class="job-modal-title">
                {{
                  editingJobId
                    ? "Edit scheduled job"
                    : "Schedule a background job"
                }}
              </div>
              <div class="job-modal-subtitle">
                Runs on a schedule, even with the browser closed, using only
                your own Azure permissions. Each run's answer appears in the
                job's conversation.
              </div>
            </div>
            <button
              class="job-modal-close"
              @click="closeJobModal"
              aria-label="Close"
            >
              <AppIcon name="close" size="20" />
            </button>
          </div>
          <div class="job-modal-body">
            <div v-if="!editingJobId" class="job-tpl-label">
              Start from a template
            </div>
            <div v-if="!editingJobId" class="job-tpl-grid">
              <button
                v-for="t in JOB_TEMPLATES"
                :key="t.label"
                class="job-tpl"
                :class="{ 'job-tpl--selected': selectedTemplate === t.label }"
                :title="t.prompt"
                @click="applyTemplate(t)"
              >
                <span class="job-tpl-name">{{ t.label }}</span>
              </button>
            </div>
            <div class="job-tpl-label">Name</div>
            <input
              v-model="newJobName"
              class="job-form-input"
              type="text"
              maxlength="60"
              placeholder="Optional — e.g. H100 capacity hunt"
            />
            <div class="job-tpl-label">What should the agent do every run?</div>
            <textarea
              ref="jobPromptEl"
              v-model="newJobPrompt"
              class="job-form-prompt"
              rows="3"
              maxlength="2000"
              placeholder="e.g. Check ND96isr H200 v5 spot capacity and quota in all my subscriptions across all regions; if deployable, tell me exactly where."
              @input="autosizeJobPrompt"
              @keydown.ctrl.enter.prevent="createJob"
              @keydown.meta.enter.prevent="createJob"
            ></textarea>
            <div class="job-tpl-label">How often?</div>
            <div class="job-freq-row">
              <button
                v-for="f in JOB_FREQUENCIES"
                :key="f.v"
                class="job-freq"
                :class="{ 'job-freq--selected': newJobInterval === f.v }"
                @click="newJobInterval = f.v"
              >
                {{ f.l }}
              </button>
            </div>
            <div class="job-freq-custom">
              <label class="job-freq-custom-label">
                or run every
                <input
                  type="number"
                  class="job-freq-custom-input"
                  :min="MIN_INTERVAL"
                  :max="MAX_INTERVAL"
                  step="1"
                  v-model.number="newJobInterval"
                  @keydown.ctrl.enter.prevent="createJob"
                  @keydown.meta.enter.prevent="createJob"
                />
                min
              </label>
              <span class="job-freq-expiry">{{
                newJobInterval < 1440
                  ? "expires after 7 days"
                  : "expires after 90 days"
              }}</span>
            </div>
            <div v-if="!jobIntervalValid" class="job-form-error">
              Enter a cadence between {{ MIN_INTERVAL }} and
              {{ MAX_INTERVAL }} minutes.
            </div>
            <label class="job-runnow">
              <input v-model="newJobRunNow" type="checkbox" />
              <span>
                {{
                  editingJobId
                    ? "Run now after saving"
                    : "Run immediately, then repeat on the schedule"
                }}
                <span class="job-runnow-hint">{{
                  editingJobId
                    ? newJobRunNow
                      ? "— triggers a run as soon as you save"
                      : "— just updates the schedule"
                    : newJobRunNow
                      ? "— results appear in its conversation when the run finishes"
                      : "— first run waits one full interval"
                }}</span>
              </span>
            </label>
            <div v-if="jobError" class="job-form-error">{{ jobError }}</div>
          </div>
          <div class="job-modal-footer">
            <span class="job-form-hint">{{
              editingJobId
                ? "Ctrl+Enter saves"
                : "Max 3 active jobs · Ctrl+Enter creates"
            }}</span>
            <div class="job-form-actions">
              <button class="job-form-cancel" @click="closeJobModal">
                Cancel
              </button>
              <button
                class="job-form-create"
                :disabled="!newJobPrompt.trim() || jobBusy || !jobIntervalValid"
                @click="createJob"
              >
                {{
                  jobBusy
                    ? editingJobId
                      ? "Saving…"
                      : "Creating…"
                    : editingJobId
                      ? "Save changes"
                      : "Create job"
                }}
              </button>
            </div>
          </div>
        </div>
      </div>
    </Teleport>

    <FeedbackDialog
      :open="feedbackOpen"
      :context="feedbackContext"
      @close="feedbackOpen = false"
    />
  </div>
</template>

<script setup>
import * as echarts from "echarts";
import hljs from "highlight.js/lib/core";
import hljsJson from "highlight.js/lib/languages/json";
import "highlight.js/styles/github-dark.css";
import {
  computed,
  nextTick,
  onBeforeUnmount,
  onMounted,
  reactive,
  ref,
  watch,
} from "vue";
import { createAssistantMessageStream } from "../lib/assistantMessageStream.js";
import {
  isValidTenantIdentifier,
  normalizeTenantIdentifier,
  withTenantIdentifier,
} from "../lib/authTenant.js";
import { describeChange } from "../lib/changeSummary.js";
import { groupChats, withQuestionTitle } from "../lib/chatGroups.js";
import {
  allowedConsentActions,
  consentActionHref,
  consentActionKey,
} from "../lib/consentActions.js";
import { mapFeatureNames, resolveCountryName } from "../lib/mapNames.js";
import { renderMarkdown } from "../lib/markdown.js";
import { formatAgo, formatUntil } from "../lib/timeFormat.js";
import {
  describeServerTurn,
  describeTurnFailure,
  formatElapsed,
  serverTurnFromProbe,
  terminalRecoveryState,
} from "../lib/turnRecovery.js";
import TurnFailureNotice from "./TurnFailureNotice.vue";
import FeedbackDialog from "./FeedbackDialog.vue";
import GeneratedFile from "./GeneratedFile.vue";
import RequestProgressCard from "./RequestProgressCard.vue";
import ActivityIndicator from "./ActivityIndicator.vue";
import AppIcon from "./AppIcon.vue";
import { JOB_TEMPLATES } from "../data/jobTemplates.js";
import { DECK_PROMPT, SCRIPT_PROMPT } from "../data/answerActions.js";
import {
  createRequestProgress,
  coverageLabel,
  describeRequestProgress,
  summarizeCoverage,
  toolCoverage,
  toolHttpStatus,
} from "../lib/requestProgress.js";
import {
  allCostsSection,
  maturityCategories,
  pricingSections,
  priceSetupRequest,
  setupDefaults,
  setupExample,
} from "../data/sidebarCategories.js";
hljs.registerLanguage("json", hljsJson);

const CHART_FONT_FAMILY = "Google Sans Flex";
const CHART_FONT_CAPTION = 13;
const CHART_FONT_LABEL = 15;
const CHART_LINE_CAPTION = 18;
const CHART_WEIGHT_MEDIUM = 500;
const CHART_WEIGHT_SEMIBOLD = 600;

// Chart text uses the app's ink colours, read from its theme tokens.
function themeToken(name, fallback) {
  const value = getComputedStyle(document.documentElement)
    .getPropertyValue(name)
    .trim();
  return value || fallback;
}
const CHART_INK = themeToken("--ink", "#1f1f1f");
const CHART_INK_MUTED = themeToken("--text-muted", "#5f6672");

const props = defineProps({
  user: { type: Object, default: null },
});
const emit = defineEmits(["logout", "login"]);

const messages = ref([]);
const input = ref("");
const pricingSetupOpen = ref(false);
const fileIndex = ref(null);
function isSuperseded(file, files) {
  return files.some((other) => other.replacesFileId === file.fileId);
}
const chatFiles = computed(() => messages.value.flatMap((message) =>
  (message.artifacts || []).filter((file) => !isSuperseded(file, message.artifacts)),
).reverse());
async function showOriginalFile(file) {
  if (fileIndex.value) fileIndex.value.open = false;
  stickToBottom.value = false;
  await nextTick();
  const card = document.getElementById(`artifact-${file.fileId}`);
  if (!card || !messagesEl.value?.contains(card)) return;
  card.focus({ preventScroll: true });
  card.scrollIntoView({ block: "center", behavior: "instant" });
}
// Sessions that currently have an in-flight stream — drives the small pulsing
// dot on each row in the Conversations sidebar so the user can tell at a
// glance which conversation is still working. Sentinel "__pending__" is used
// while a brand-new session is waiting for the backend to assign its id.
const runningSessions = reactive(new Set());
// Non-reactive lifecycle state for each active stream. UI reactivity comes
// from runningSessions; this map isolates abort/stop/recovery state so a Stop
// in one conversation can never abort a different background conversation.
const activeStreams = new Map();
// Bumped only when the user deliberately changes what they are looking at
// (New chat / picking another conversation). A turn compares this against the
// value it captured at send time to decide whether its answer still belongs on
// screen — see isActiveView() in send().
let viewEpoch = 0;
// `streaming` is derived: true iff the currently-viewed session has an
// in-flight stream. This lets the user navigate to a different session
// while another keeps running in the background — the input box is only
// disabled for the session that is actually busy.
const streaming = computed(() =>
  runningSessions.has(currentSessionId.value || "__pending__"),
);
const streamBuffer = ref("");
const streamFailure = ref(null);
const activeTools = ref([]);
// Per-session live-stream tool calls / charts. Keyed by sessionId (or the
// "__pending__" sentinel before the server echoes the real id). This keeps
// each in-flight stream's UI state isolated so switching between concurrently
// streaming sessions never blanks out the right-rail tool list. The visible
// streamToolCalls / streamCharts are computeds derived from these maps for
// whichever session the user is currently viewing.
const perSessionToolCalls = reactive(new Map());
const perSessionCharts = reactive(new Map());
const perSessionArtifacts = reactive(new Map());
// Per-session ephemeral "cooling down" ghost rows. NOT persisted into
// messages/IndexedDB — they vanish at stream end. Each entry:
// { _uid, _isCooler:true, tool, url, attempt, wait, status, ts, expanded, _timer }
const perSessionCoolers = reactive(new Map());
const streamToolCalls = computed(
  () => perSessionToolCalls.get(currentSessionId.value || "__pending__") || [],
);
const streamCharts = computed(
  () => perSessionCharts.get(currentSessionId.value || "__pending__") || [],
);
const streamArtifacts = computed(
  () => perSessionArtifacts.get(currentSessionId.value || "__pending__") || [],
);
const streamCoolers = computed(
  () => perSessionCoolers.get(currentSessionId.value || "__pending__") || [],
);
const streamFollowUp = ref(null);
const streamReasoning = ref("");
// Reasoning since the last tool or text boundary; its latest **heading** is
// the live status while the model thinks between tool rounds.
const reasoningSegment = ref("");
const reasoningOpen = ref(true);
const MAX_THINKING_CHARS = 60000;
// True while answer text is the newest stream event, so the activity row
// steps aside for the text and returns when the model goes back to tools.
const streamWriting = ref(false);
const deckPreview = ref(null);
const deckPreviewHtml = ref("");
const deckPreviewLoading = ref(false);
const deckPreviewError = ref("");
const deckPreviewOverlayEl = ref(null);
let deckPreviewRequest = 0;
const messagesEl = ref(null);
const inputEl = ref(null);
const chartInstances = [];
// ResizeObservers created per mounted chart — tracked so wipes/unmount can
// disconnect them (they'd otherwise keep observing detached DOM forever).
const chartResizeObservers = [];
let chartSizePollTimer = null;
let chartSizePollWorker = null;
let chartSizePollWorkerUrl = "";

function disposeMountedCharts() {
  for (const observer of chartResizeObservers) {
    try {
      observer.disconnect();
    } catch {}
  }
  chartResizeObservers.length = 0;
  for (const instance of chartInstances) {
    try {
      instance.__finopsResizeObserver?.disconnect();
      if (!instance.isDisposed?.()) instance.dispose();
    } catch {}
  }
  chartInstances.length = 0;
}

// ── Uploaded attachments ────────────────────────────────────────────
const attachments = ref([]); // [{ fileId, fileName, kind, sizeBytes, uploading?, error? }]
const hasPendingUploads = computed(() =>
  attachments.value.some((att) => att.uploading || (!att.fileId && !att.error)),
);
const dragActive = ref(false);
const fileInputEl = ref(null);
let dragCounter = 0;
let sendWaitingForUploads = false;

async function waitForAttachmentUploads(timeoutMs = 30000) {
  const deadline = Date.now() + timeoutMs;
  while (hasPendingUploads.value && Date.now() < deadline) {
    await new Promise((resolve) => setTimeout(resolve, 100));
  }
  return !hasPendingUploads.value;
}

function openFilePicker() {
  fileInputEl.value?.click();
}

async function onFilePicked(ev) {
  const files = Array.from(ev.target.files || []);
  await uploadFiles(files);
  if (fileInputEl.value) fileInputEl.value.value = "";
}

function onDragEnter(ev) {
  ev.preventDefault();
  if (!ev.dataTransfer?.types?.includes("Files")) return;
  dragCounter++;
  dragActive.value = true;
}
function onDragLeave(ev) {
  ev.preventDefault();
  dragCounter = Math.max(0, dragCounter - 1);
  if (dragCounter === 0) dragActive.value = false;
}
function onDragOver(ev) {
  if (ev.dataTransfer?.types?.includes("Files")) ev.preventDefault();
}
async function onDrop(ev) {
  ev.preventDefault();
  dragCounter = 0;
  dragActive.value = false;
  const files = Array.from(ev.dataTransfer?.files || []);
  if (files.length) await uploadFiles(files);
}

const IMAGE_KINDS = new Set(["image", "png", "jpg", "jpeg", "gif", "webp"]);
const isImageAttachment = (att) =>
  IMAGE_KINDS.has((att.kind || "").toLowerCase());

// Paste-to-attach: screenshots copied to the clipboard (Win+Shift+S, browser
// right-click → Copy image, etc.) upload straight from Ctrl+V in the input.
// Text pastes are untouched — we only intercept when an image file is present.
async function onPaste(ev) {
  const items = Array.from(ev.clipboardData?.items || []);
  const imageItems = items.filter(
    (it) => it.kind === "file" && it.type.startsWith("image/"),
  );
  if (!imageItems.length) return;
  ev.preventDefault();
  const stamp = new Date().toISOString().replace(/[-:T]/g, "").slice(0, 14);
  const files = imageItems
    .map((it, i) => {
      const f = it.getAsFile();
      if (!f) return null;
      // Clipboard images arrive as a generic "image.png" — give screenshots a
      // distinguishable, timestamped name.
      const ext = (f.type.split("/")[1] || "png").replace("jpeg", "jpg");
      const generic = !f.name || /^image\.(png|jpe?g|gif|webp)$/i.test(f.name);
      const name = generic
        ? `screenshot-${stamp}${i ? `-${i + 1}` : ""}.${ext}`
        : f.name;
      return new File([f], name, { type: f.type });
    })
    .filter(Boolean);
  if (files.length) await uploadFiles(files);
}

async function uploadFiles(files) {
  for (const file of files) {
    const placeholder = {
      uid: `att-${Date.now()}-${Math.random().toString(36).slice(2, 8)}`,
      fileId: null,
      fileName: file.name,
      kind: (file.name.split(".").pop() || "").toLowerCase(),
      sizeBytes: file.size,
      uploading: true,
      error: null,
      preview: null,
      // Local thumbnail for image chips — revoked when the chip is removed.
      thumbUrl: file.type?.startsWith("image/")
        ? URL.createObjectURL(file)
        : null,
    };
    attachments.value.push(placeholder);
    try {
      const fd = new FormData();
      fd.append("file", file, file.name);
      const res = await fetch("/api/upload", { method: "POST", body: fd });
      if (!res.ok) throw new Error(`upload failed (${res.status})`);
      const data = await res.json();
      const result = data.files?.[0];
      if (!result?.ok) throw new Error(result?.error || "upload rejected");
      // Locate by stable uid, never by the original array index: another
      // attachment may have been removed while this upload was in flight.
      const idx = attachments.value.findIndex(
        (att) => att.uid === placeholder.uid,
      );
      if (idx < 0) {
        // The user cleared/removed this chip before the upload completed. The
        // server now has a fileId, so delist it rather than invisibly attaching
        // it to the next prompt.
        try {
          await fetch(`/api/uploads/${encodeURIComponent(result.fileId)}`, {
            method: "DELETE",
          });
        } catch {}
        continue;
      }
      attachments.value[idx] = {
        ...attachments.value[idx],
        fileId: result.fileId,
        kind: result.kind,
        sizeBytes: result.sizeBytes,
        preview: result.preview || null,
        uploading: false,
        error: null,
      };
    } catch (e) {
      const idx = attachments.value.findIndex(
        (att) => att.uid === placeholder.uid,
      );
      if (idx >= 0) {
        attachments.value[idx] = {
          ...attachments.value[idx],
          uploading: false,
          error: e.message || String(e),
        };
      }
    }
  }
}

async function removeAttachment(att) {
  // Drop from the client list immediately, and tell the server to remove it
  // from the per-user listing so the next chat turn no longer surfaces this
  // fileId in the [UPLOADED FILES…] context block. The temp file is kept
  // on disk so prior tool-call results in chat history remain valid; full
  // disposal follows the upload retention policy.
  attachments.value = attachments.value.filter((a) => a !== att);
  // Let Vue unmount the <img> before invalidating its blob URL. Revoking while
  // the thumbnail is still loading produces a visible console/request error.
  await nextTick();
  if (att.thumbUrl) {
    try {
      URL.revokeObjectURL(att.thumbUrl);
    } catch {}
  }
  if (att.fileId) {
    try {
      await fetch(`/api/uploads/${encodeURIComponent(att.fileId)}`, {
        method: "DELETE",
      });
    } catch {}
  }
}

async function clearAttachments(notifyServer = true) {
  const removed = attachments.value;
  attachments.value = [];
  await nextTick();
  for (const att of removed) {
    if (att.thumbUrl) {
      try {
        URL.revokeObjectURL(att.thumbUrl);
      } catch {}
    }
  }
  if (notifyServer) {
    await Promise.all(
      removed
        .filter((att) => att.fileId)
        .map(async (att) => {
          try {
            await fetch(`/api/uploads/${encodeURIComponent(att.fileId)}`, {
              method: "DELETE",
            });
          } catch {}
        }),
    );
  }
}

function formatBytes(n) {
  if (n < 1024) return `${n} B`;
  if (n < 1024 * 1024) return `${(n / 1024).toFixed(1)} KB`;
  return `${(n / 1024 / 1024).toFixed(1)} MB`;
}

// ── File classifier ────────────────────────────────────────────────────────────
// Inspects filename + preview to label each upload (e.g. "Cost / billing data",
// "Advisor recommendations") so the Analyze prompt can tell the LLM what kind
// of files it's getting. Purely descriptive — no per-purpose prompt menus.
const PURPOSE_LABELS = {
  cost_data: "Cost / billing data",
  resource_inventory: "Resource inventory",
  advisor_recs: "Advisor recommendations",
  cost_summary: "Cost summary / report data",
  audit_log: "Log / audit trail",
  notes_md: "Notes / markdown",
  finops_report_pdf: "FinOps report (PDF)",
  spreadsheet_inventory: "Multi-sheet workbook",
  image: "Screenshot / image",
};

function classifyAttachment(att) {
  const name = (att.fileName || "").toLowerCase();
  const kind = att.kind;
  const preview = att.preview || {};
  const cols = (preview.columns || []).map((c) => String(c).toLowerCase());
  const any = (...needles) => needles.some((n) => cols.includes(n));

  if (["csv", "tsv", "parquet"].includes(kind)) {
    if (
      any("pretaxcost", "cost", "unitprice") &&
      any("servicename", "meterid", "meter", "metercategory")
    )
      return PURPOSE_LABELS.cost_data;
    if (
      any("id", "resourceid") &&
      any("type", "sku", "skuname", "resourcetype")
    )
      return PURPOSE_LABELS.resource_inventory;
    if (/cost|spend|billing|usage/.test(name)) return PURPOSE_LABELS.cost_data;
    if (/inventory|resource|asset/.test(name))
      return PURPOSE_LABELS.resource_inventory;
  }
  if (kind === "xlsx") return PURPOSE_LABELS.spreadsheet_inventory;
  if (kind === "json") {
    if (preview.shape === "array") {
      const sample = preview.first_items?.[0] || {};
      const keys = Object.keys(sample).map((k) => k.toLowerCase());
      if (
        keys.includes("category") &&
        (keys.includes("impact") || keys.includes("shortdescription"))
      )
        return PURPOSE_LABELS.advisor_recs;
      if (/advisor|recommend/.test(name)) return PURPOSE_LABELS.advisor_recs;
    } else if (preview.shape === "object") {
      const schemaKeys = Object.keys(preview.schema || {}).map((k) =>
        k.toLowerCase(),
      );
      if (
        schemaKeys.some((k) =>
          /total|byservice|bysubscription|anomal|tagbreakdown|forecast/.test(k),
        )
      )
        return PURPOSE_LABELS.cost_summary;
    }
    if (/cost|export|summary|report/.test(name))
      return PURPOSE_LABELS.cost_summary;
  }
  if (kind === "pdf") return PURPOSE_LABELS.finops_report_pdf;
  if (isImageAttachment({ kind })) return PURPOSE_LABELS.image;
  if (kind === "txt") {
    if (/\.log$/.test(name) || /audit|access|trace/.test(name))
      return PURPOSE_LABELS.audit_log;
    if (/\.md$/.test(name) || /note|playbook|finding|review/.test(name))
      return PURPOSE_LABELS.notes_md;
  }
  return `${kind.toUpperCase()} file`;
}

const readyAttachments = computed(() =>
  attachments.value.filter((a) => a.fileId && !a.error),
);

const analyzePrompt = computed(() => {
  const list = readyAttachments.value;
  if (!list.length) return "";
  // Image-only attachments: the screenshots ride along as vision input — no
  // QueryUploadedFile involved. Ask for a visual read instead of schema calls.
  if (list.every(isImageAttachment)) {
    const names = list.map((a) => `'${a.fileName}'`).join(", ");
    return `Look at the attached ${list.length === 1 ? "screenshot" : `${list.length} screenshots`} (${names}). Describe what it shows, extract every number/cost/resource name visible, and give the top FinOps insights or anomalies you can read from it. If it shows an Azure portal view (cost analysis, Advisor, resource list), relate what you see to concrete next optimization actions. End with **3 distinct next actions as [label](prompt:instruction) links**.`;
  }
  if (list.length === 1) {
    const a = list[0];
    const label = classifyAttachment(a);
    return `Analyze the uploaded file '${a.fileName}' (${label}). The schema is already in your context — go straight to the most useful aggregate/filter calls (no preview round-trip). Produce: (1) one-paragraph summary of what the data is, (2) 3-5 key numbers, (3) the top 3 FinOps insights or anomalies, (4) **end with 3 distinct next actions as [label](prompt:instruction) links** — e.g. drill into the top finding, generate a remediation script for the top issue, build a CFO summary deck.`;
  }
  const labels = [...new Set(list.map(classifyAttachment))];
  return `Analyze the ${list.length} uploaded files (${labels.join(", ")}). The schema for each is already in your context — pick the right QueryUploadedFile calls (filter / aggregate / json_path / text_range) instead of dumping rows. Produce a one-page assessment: (1) what each file contains in one line, (2) cross-file insights where they relate (e.g. join cost data with inventory, match Advisor recs to actual cost), (3) the top 5 FinOps opportunities ranked by $ impact, (4) **end with 3 distinct next actions as [label](prompt:instruction) links** — each must reference a concrete entity from the analysis. Suggested mix: deep-dive into the #1 opportunity, generate a remediation script, build a CFO deck.`;
});

function autoGrowInput() {
  const el = inputEl.value;
  if (!el) return;
  el.style.height = "auto";
  el.style.height = Math.min(el.scrollHeight, 400) + "px";
  el.style.overflowY = el.scrollHeight > 400 ? "auto" : "hidden";
}

// Smooth text reveal — drains pending chars fast enough to never lag behind the LLM
let pendingText = "";
let textAnimFrame = null;

function enqueueText(text) {
  // Background tab: requestAnimationFrame is fully suspended, so the rAF
  // drain below never runs and text piles up invisibly — the AI looked
  // "stopped" until the tab was refocused (and then crawled at ~600 chars/s).
  // When hidden, skip the animation entirely and render synchronously.
  if (document.hidden) {
    flushText();
    streamBuffer.value += text;
    return;
  }
  pendingText += text;
  if (!textAnimFrame) drainText();
}

function drainText() {
  if (pendingText.length === 0) {
    textAnimFrame = null;
    return;
  }
  // Reveal ~10 chars per frame (60fps = ~600 chars/sec — faster than any LLM)
  const batch = Math.min(10, pendingText.length);
  streamBuffer.value += pendingText.slice(0, batch);
  pendingText = pendingText.slice(batch);
  textAnimFrame = requestAnimationFrame(drainText);
}

function flushText() {
  if (textAnimFrame) {
    cancelAnimationFrame(textAnimFrame);
    textAnimFrame = null;
  }
  if (pendingText.length > 0) {
    streamBuffer.value += pendingText;
    pendingText = "";
  }
}

// Flush the animation queue the moment the tab goes to the background — any
// chars already queued for rAF would otherwise be frozen mid-word until the
// user returns. (New chars arriving while hidden take the synchronous path
// in enqueueText above; the SSE reader itself is not throttled by browsers.)
//
// Backgrounding/minimizing is ALSO where connections break. On desktop the
// fetch usually stays alive (throttled) and self-heals on return; on mobile or
// aggressive tab-freezing it can be severed. The backend never aborts the turn
// on client disconnect — it keeps generating and persists the answer to disk
// (see ChatEndpoints RequestAborted handler) — so recovery is always a matter
// of reloading the persisted transcript, NOT re-running anything.
//
// Critical: we do NOT abort or reload a still-running stream on a client-side
// timer. Reasoning models are legitimately silent for many seconds (time to
// first token was measured at ~3.5s; long tool calls far longer), so any
// "no bytes for N ms ⇒ dead" heuristic produces false positives that kill
// healthy answers. We only reconcile once the client stream has actually ended.
function onVisibilityChange() {
  progressNow.value = Date.now();
  documentIsHidden.value = document.hidden;
  if (document.hidden) {
    flushText();
    const sid = currentSessionId.value;
    hiddenDuringStream = !!(sid && runningSessions.has(sid));
    window.__trackAppInsightsEvent?.("chat.tab.hidden", {
      sessionId: sid || "",
      streaming: String(streaming.value),
      runningWhenHidden: String(hiddenDuringStream),
    });
    return;
  }

  const sid = currentSessionId.value;
  const wasStreaming = hiddenDuringStream;
  hiddenDuringStream = false;
  window.__trackAppInsightsEvent?.("chat.tab.visible", {
    sessionId: sid || "",
    wasStreamingWhenHidden: String(wasStreaming),
    stillRunning: String(!!(sid && runningSessions.has(sid))),
  });

  // Converge the viewport: content rendered synchronously while hidden
  // (rAF and ResizeObserver delivery are suspended in background tabs) —
  // pin back to the newest content if the user was following.
  scrollToBottom();

  // The "come back" moment: refresh job statuses immediately so the pane shows
  // what ran while the tab was away (fresh lastRun/nextRun/running states).
  loadJobs();

  // Always reconcile on return — covers both "stream ended while away" (reload
  // the persisted answer) and "stream still running" (arm the zombie probe in
  // case the connection died silently while frozen). No-ops fast when idle.
  if (sid) reconcileSessionAfterReturn(sid, "visibility");
}

// Backup trigger: some browsers (notably Firefox) don't fire visibilitychange
// when a window is minimized/restored, but window focus always fires.
function onWindowFocus() {
  progressNow.value = Date.now();
  const sid = currentSessionId.value;
  if (sid) reconcileSessionAfterReturn(sid, "focus");
}

// Non-destructive recovery after the tab/window regains focus.
// • Stream still running client-side → arm the zombie probe: it watches the
//   SERVER's persisted transcript and only aborts the client stream once the
//   answer is provably on disk yet undelivered (never a client-silence timer,
//   which would kill healthy streams during long think/tool phases).
// • Stream already ended without showing the answer (severed while frozen →
//   "Connection lost", or nothing rendered) → recover from the persisted
//   transcript via the tail-match poller.
//
// True if an assistant message actually carries a delivered answer — text, a
// chart or a generated deck/script. A bare "Connection lost" placeholder
// (severed stream) does NOT count, so recovery still fires
// for it. Used to decide whether a returning tab is still waiting on an answer
// or already has one.
function assistantTurnHasOutput(m) {
  if (!m || m.role !== "assistant") return false;
  const text = String(m.content || "");
  if (text.includes("Connection lost")) return false;
  return !!(
    text.trim() ||
    (m.charts && m.charts.length) ||
    m.artifacts?.length ||
    m.html ||
    m.script
  );
}

async function reconcileSessionAfterReturn(sid, reason) {
  if (!sid || sid === "__pending__") return;
  if (runningSessions.has(sid)) {
    startZombieProbe(sid);
    return;
  }
  // Only reconcile when THIS view is actually waiting on an answer: the last
  // question the user asked has no answer yet (or the answer failed with a
  // "Connection lost" placeholder). An empty/new conversation — or one that
  // already ends in a real answer — has nothing to recover. Reconnecting on
  // those was the bug: a fresh session flashed a phantom "⏳ Reconnecting…"
  // notice (and polled for 3 min) even though no turn was ever in flight.
  const msgs = messages.value;
  let lastUserIdx = -1;
  for (let i = msgs.length - 1; i >= 0; i--) {
    if (msgs[i].role === "user") {
      lastUserIdx = i;
      break;
    }
  }
  if (lastUserIdx < 0) return; // no question in this view — nothing to reconnect
  // A scheduled job's conversation is driven by the SERVER (runs land in the
  // persisted transcript; the job follow loop repaints) — the reconnect
  // recovery would show a phantom "⏳ Reconnecting — your last answer…" pill
  // for a turn this browser never sent.
  if (currentJob.value?.sessionId === sid) return;
  if (String(msgs[lastUserIdx].content || "").startsWith("[SCHEDULED JOB RUN"))
    return;
  let answered = false;
  for (let i = lastUserIdx + 1; i < msgs.length; i++) {
    if (assistantTurnHasOutput(msgs[i])) {
      answered = true;
      break;
    }
  }
  if (answered) return; // answer already visible — nothing to do
  window.__trackAppInsightsEvent?.("chat.reattach.recover", {
    sessionId: sid,
    reason: reason || "",
  });
  const lastUser = msgs[lastUserIdx];
  await tryRecoverPersistedAnswer(sid, String(lastUser.content || ""));
}

// ── Persisted-transcript recovery ──
// The backend never aborts a turn on client disconnect: the agent keeps
// running and the server persists the transcript as it goes. So
// whenever the client's SSE dies (background-tab freeze, minimize, network
// drop, page reload), the answer WILL appear in /api/sessions/{id}/messages —
// we wait for it and repaint. The owner-checked active gate and durable outcomes
// distinguish a still-running turn from an error, timeout or explicit Stop.

const normText = (s) =>
  String(s || "")
    .replace(/\s+/g, " ")
    .trim()
    .toLowerCase();

// Reads the persisted tail for a session: does the LAST user message match the
// prompt we're recovering, and does a non-empty assistant answer follow it?
async function fetchPersistedTail(sid, normPrompt) {
  try {
    const r = await fetch(`/api/sessions/${encodeURIComponent(sid)}/messages`);
    if (!r.ok) return null;
    const msgs = (await r.json()).messages || [];
    let lastUserIdx = -1;
    for (let i = msgs.length - 1; i >= 0; i--) {
      if (msgs[i].role === "user") {
        lastUserIdx = i;
        break;
      }
    }
    if (lastUserIdx < 0) return { matched: false, answered: false, ansLen: 0 };
    const u = normText(msgs[lastUserIdx].content);
    const matched =
      !normPrompt ||
      u === normPrompt ||
      u.includes(normPrompt.slice(0, 80)) ||
      normPrompt.includes(u.slice(0, 80));
    let ansLen = 0;
    let answered = false;
    for (let i = lastUserIdx + 1; i < msgs.length; i++) {
      if (assistantTurnHasOutput(msgs[i])) {
        answered = true;
        ansLen += String(msgs[i].content || "").trim().length;
        ansLen += (msgs[i].artifacts?.length || 0) + (msgs[i].charts?.length || 0);
      }
    }
    return {
      matched,
      exactMatch: !normPrompt || u === normPrompt,
      answered,
      ansLen,
      userMessageCount: msgs.filter((message) => message.role === "user")
        .length,
    };
  } catch {
    return null;
  }
}

async function fetchTerminalRecoveryState(sid, tail) {
  if (!tail?.exactMatch) return null;
  const token = serverTurnPollToken;
  try {
    const [activeResponse, outcomesResponse] = await Promise.all([
      fetch(`/api/sessions/${encodeURIComponent(sid)}/active`),
      fetch(`/api/sessions/${encodeURIComponent(sid)}/outcomes`),
    ]);
    if (!activeResponse.ok || !outcomesResponse.ok) {
      console.warn(
        "Could not verify terminal turn status",
        activeResponse.status,
        outcomesResponse.status,
      );
      return null;
    }
    const [active, outcomes] = await Promise.all([
      activeResponse.json(),
      outcomesResponse.json(),
    ]);
    if (token === serverTurnPollToken) noteServerTurn(sid, active);
    return terminalRecoveryState(
      active.active,
      outcomes.outcomes,
      tail.userMessageCount,
    );
  } catch (error) {
    console.warn(
      "Could not verify terminal turn status",
      error?.name || "Error",
    );
    return null;
  }
}

// ── Single transient status pill ──
// EVERY "working / reconnecting / scheduled run / busy" notice writes this ONE
// ref, rendered once below the transcript. The messages[] array only ever
// contains real conversation content — the old design spliced pills INTO the
// transcript from five independent pollers, which stacked contradictory
// banners and left them stuck above real messages forever.
const sessionNotice = ref(null); // { kind, text } | null
const progressNow = ref(Date.now());
let progressTimer = null;
function progressView(progress) {
  return describeRequestProgress(progress, progressNow.value);
}
// A turn the server is running for the viewed conversation while this tab has
// no stream for it (page reloaded mid-answer, stream severed, or a send that
// bounced as busy). Without it the composer offered no Stop and the wait was a
// static pill, so a long turn read as an app that "doesn't respond".
const serverTurn = ref(null); // serverTurnFromProbe() shape | null
const serverTurnStoppable = computed(() => {
  const turn = serverTurn.value;
  return (
    !!turn &&
    !turn.scheduled &&
    !streaming.value &&
    turn.sessionId === currentSessionId.value
  );
});
const serverTurnDetail = computed(() => {
  const turn = serverTurn.value;
  if (!turn || turn.sessionId !== currentSessionId.value) return "";
  return describeServerTurn(turn, progressNow.value);
});
// Start times of this tab's live streams, keyed like runningSessions, so the
// streaming header can show that a long first model round is still alive.
const streamStartedAt = reactive(new Map());
const liveTurnElapsed = computed(() => {
  if (!streaming.value) return "";
  const started = streamStartedAt.get(currentSessionId.value || "__pending__");
  if (!started || progressNow.value - started < 3000) return "";
  return formatElapsed(progressNow.value - started);
});
const sessionNoticeText = computed(() => {
  const notice = sessionNotice.value;
  if (!notice?.progress) {
    const detail = ["working", "reconnecting", "busy"].includes(notice?.kind)
      ? serverTurnDetail.value
      : "";
    return detail ? `${notice.text} ${detail}` : notice?.text || "";
  }
  const view = progressView(notice.progress);
  return `${view.title}. ${view.detail}`;
});
watch(
  () =>
    [...perSessionCoolers.values()].some((items) => items.length > 0) ||
    sessionNotice.value?.progress?.deadline > progressNow.value ||
    !!serverTurn.value ||
    streamStartedAt.size > 0,
  (active) => {
    if (active && !progressTimer) {
      progressNow.value = Date.now();
      progressTimer = setInterval(() => {
        progressNow.value = Date.now();
      }, 1000);
    } else if (!active && progressTimer) {
      clearInterval(progressTimer);
      progressTimer = null;
    }
  },
);
const sessionConsentActions = reactive(new Map());
// A consent button for access the user has since granted would read as a failed grant, notably after the consent
// redirect reloads the page and the conversation replays.
const activeConsentActions = computed(() =>
  (sessionConsentActions.get(currentSessionId.value) || []).filter(
    (action) => !consentTierGranted(consentActionKey(action.href)),
  ),
);
const sessionChanges = reactive(new Map());
const activeChanges = computed(
  () => sessionChanges.get(currentSessionId.value) || [],
);
function rememberChange(sessionId, change) {
  if (!/^[\w.:-]{1,128}$/.test(change?.requestId || "")) return;
  const changes = sessionChanges.get(sessionId) || [];
  if (changes.some((item) => item.requestId === change.requestId)) return;
  sessionChanges.set(sessionId, [
    ...changes,
    { ...change, acknowledged: false },
  ]);
}
const changeStatusLabels = {
  awaitingApproval: "awaiting your approval",
  approved: "approved",
  rejected: "rejected",
  superseded: "not applied (a new message was sent instead)",
  expired: "no longer awaiting approval",
};
function changeStatusLabel(change) {
  return changeStatusLabels[change.status] || change.status;
}
// The answer travels with the next chat turn: Agent Framework runs the held
// call only when that turn approves it, and any other message rejects it.
let pendingApproval = null;
function reviewChange(change, approve) {
  if (streaming.value || change.status !== "awaitingApproval") return;
  if (approve && change.acknowledged !== true) return;
  pendingApproval = { requestId: change.requestId, approved: approve };
  sendQuestion(
    approve
      ? `Approved: ${change.method} ${change.target}`
      : `Rejected: ${change.method} ${change.target}`,
  );
}
function settleChanges(sessionId, approval) {
  for (const change of sessionChanges.get(sessionId) || []) {
    if (change.status !== "awaitingApproval") continue;
    change.status =
      approval?.requestId === change.requestId
        ? approval.approved
          ? "approved"
          : "rejected"
        : "superseded";
  }
}
// Only the host's own consent routes, with its own labels, become buttons (lib/consentActions.js).
function consentTierGranted(tier) {
  return {
    base: azureConnected.value,
    loganalytics: logAnalyticsEnabled.value,
    storage: storageEnabled.value,
    licenses: licensesEnabled.value,
    chargeback: chargebackEnabled.value,
    copilotcost: copilotCostEnabled.value,
    copilotchanges: copilotChangesEnabled.value,
    github: gitHubConnected.value,
  }[tier] === true;
}
// The host asks for consent during a turn only when it has no usable token for that access (consent revoked, or scopes
// added since it was granted), so the access is offered again instead of showing as consented with no way to re-grant.
function markConsentNeeded(tier) {
  const flag = {
    loganalytics: logAnalyticsEnabled,
    storage: storageEnabled,
    licenses: licensesEnabled,
    chargeback: chargebackEnabled,
    copilotcost: copilotCostEnabled,
    copilotchanges: copilotChangesEnabled,
    github: gitHubConnected,
  }[tier];
  if (flag) flag.value = false;
}
function setNotice(kind, text, progress = null) {
  sessionNotice.value = { kind, text, progress };
}
function clearNotice(...kinds) {
  if (!sessionNotice.value) return;
  if (kinds.length === 0 || kinds.includes(sessionNotice.value.kind))
    sessionNotice.value = null;
}

// Exact text of the recovery banner.
const RECONNECT_NOTICE_TEXT =
  "⏳ Reconnecting — your last answer is still being generated and will appear here when ready.";

// Idempotent + cheap: safe to call on every poll tick.
function setReconnectNotice() {
  setNotice("reconnecting", RECONNECT_NOTICE_TEXT);
}
function clearReconnectNotice() {
  clearNotice("reconnecting");
}

// ── Terminal turn markers ──
// One wording for each terminal state, used by the live stream, the transcript
// replay and the recovery guard alike, so a turn can never be described three
// different ways depending on which path noticed it.
const STOPPED_MARKER_TEXT = "You stopped this response before it finished.";
const NO_ANSWER_MARKER_TEXT = "No answer was generated for this message.";

// ── Stopped-turn registry ──
// A turn the user explicitly stopped is aborted server-side, so no answer will
// ever persist for it. Recovery has three entry points (tab return, page reload,
// severed stream); rather than teach each one the rule, they all funnel through
// tryRecoverPersistedAnswer, which consults this registry. Survives reload via
// sessionStorage because the reload path is exactly where it matters.
const STOPPED_TURNS_KEY = "finops_stopped_turns";
function promptOccurrence(list, prompt, throughIndex = list.length - 1) {
  const normalized = normText(prompt);
  let occurrence = 0;
  for (let i = 0; i <= throughIndex && i < list.length; i++) {
    if (list[i]?.role === "user" && normText(list[i].content) === normalized)
      occurrence++;
  }
  return Math.max(occurrence, 1);
}
function stoppedTurnKey(sid, prompt, occurrence) {
  return sid + "|" + normText(prompt).slice(0, 200) + "|" + occurrence;
}
function loadStoppedTurns() {
  try {
    return new Set(
      JSON.parse(sessionStorage.getItem(STOPPED_TURNS_KEY) || "[]"),
    );
  } catch {
    return new Set();
  }
}
function markTurnStopped(sid, prompt) {
  if (!sid || sid === "__pending__") return;
  const occurrence = promptOccurrence(messages.value, prompt);
  const keys = [
    ...loadStoppedTurns(),
    stoppedTurnKey(sid, prompt, occurrence),
  ].slice(-20);
  try {
    sessionStorage.setItem(STOPPED_TURNS_KEY, JSON.stringify(keys));
  } catch {}
}
function isTurnStopped(sid, prompt, list = messages.value, throughIndex) {
  const occurrence = promptOccurrence(
    list,
    prompt,
    throughIndex ?? list.length - 1,
  );
  return loadStoppedTurns().has(stoppedTurnKey(sid, prompt, occurrence));
}

// Keeps the wording honest across a reload: a turn the user stopped should keep
// saying so, not silently downgrade to the generic "no answer" phrasing.
function markerForTurn(sid, userMsg, list = messages.value, userIndex) {
  const prompt = userMsg && userMsg.role === "user" ? userMsg.content : "";
  return prompt && isTurnStopped(sid, prompt, list, userIndex)
    ? STOPPED_MARKER_TEXT
    : NO_ANSWER_MARKER_TEXT;
}

// True when the transcript already ends in an explicit "no answer" marker, i.e.
// the last question on screen has been resolved as "this will never be answered".
function transcriptEndsWithNoAnswerMarker() {
  const last = messages.value[messages.value.length - 1];
  return (
    !!last &&
    last.role === "system" &&
    (last.terminalStatus ||
      last.content === STOPPED_MARKER_TEXT ||
      last.content === NO_ANSWER_MARKER_TEXT)
  );
}

// Appends the stopped marker unless it is already the last thing on screen.
function ensureStoppedMarker(promptText) {
  const msgs = messages.value;
  const last = msgs[msgs.length - 1];
  if (last && last.role === "system" && last.content === STOPPED_MARKER_TEXT)
    return;
  // Only annotate the turn it actually belongs to. Without this a reloaded or
  // empty view whose id still matched the registry got a lone marker with no
  // question above it.
  if (
    !last ||
    last.role !== "user" ||
    normText(last.content) !== normText(promptText || "")
  )
    return;
  msgs.push({ role: "system", content: STOPPED_MARKER_TEXT });
}

// Recover the answer for a lost turn from the persisted transcript. Polls the
// tail until the assistant's answer for THIS prompt appears (instant if it
// already landed while the tab was away), repaints, then keeps watching
// briefly: if the persisted answer keeps growing (mid-turn narration → final
// answer), repaint again so the UI always converges on the final state.
// Returns true once recovered; false on timeout/abandon. ALWAYS leaves at most
// one banner behind and clears it on every exit path — an orphaned/duplicated
// "Reconnecting…" banner that never converges was the bug this guards against.
async function tryRecoverPersistedAnswer(sid, promptText, streamId = "") {
  if (!sid || sid === "__pending__") return false;
  // No specific in-flight turn to recover (empty/new conversation) — never show
  // the "⏳ Reconnecting…" notice or start the poller for nothing.
  if (!String(promptText || "").trim()) return false;
  // Strongest form of the "nothing to recover" rule, and the one that does not
  // depend on knowing the session id: the transcript already ENDS in an explicit
  // "no answer" marker, so there is no answer coming for it. This covers the
  // first-turn stop, where the server had not yet announced the session id when
  // the user hit Stop, so the registry below could never have recorded it.
  if (transcriptEndsWithNoAnswerMarker()) {
    clearReconnectNotice();
    return false;
  }
  // Single choke point for the "user stopped it" rule — every recovery entry
  // point lands here. Without this the poller advertises "still being generated"
  // for the full 15-minute budget and then falsely reports "Connection lost",
  // for a turn the server already aborted on purpose. Survives a page reload,
  // where the in-memory marker above is gone.
  if (isTurnStopped(sid, promptText)) {
    clearReconnectNotice();
    ensureStoppedMarker(promptText);
    return false;
  }
  if (reconcilingSid === sid) return false; // a poller is already on it
  const normPrompt = normText(promptText);
  // "Is this recovering turn still the one on screen?" — the gate for painting
  // into the view. NOT a strict currentSessionId===sid check: for ANON users
  // loadSessions() resets currentSessionId to null after every turn (it runs in
  // send()'s finally), so strict equality would make recovery stand down
  // instantly and SILENTLY — no banner, no answer. Treat null as "still here"
  // but confirm the recovering prompt is still the last question displayed, so a
  // "New chat" or a switch to another conversation correctly hands off the view.
  const isVisible = () => {
    const cur = currentSessionId.value;
    if (cur && cur !== sid) return false; // switched to a different conversation
    const msgs = messages.value;
    for (let i = msgs.length - 1; i >= 0; i--) {
      if (msgs[i].role === "user") {
        const u = normText(msgs[i].content);
        return (
          u === normPrompt ||
          u.includes(normPrompt.slice(0, 40)) ||
          normPrompt.includes(u.slice(0, 40))
        );
      }
    }
    return false; // view cleared / brand-new session — hands off
  };
  reconcilingSid = sid;
  let recovered = false;
  let bannerShown = false;
  try {
    // Cover the backend's full per-turn budget (ActiveTurns staleness cap is
    // 15 min): a "score my whole estate / all regions × all subscriptions"
    // turn makes dozens of tool calls and persists NOTHING until the final
    // answer, so the old 3-min deadline gave up while the agent was still
    // working — leaving a permanently stuck "Reconnecting…" banner. Poll
    // interval backs off 3s→10s to keep the request count sane over 15 min.
    const deadline = Date.now() + 900000; // 15 min
    let pollMs = 3000;
    while (Date.now() < deadline) {
      // The user started a NEW live turn in this view — the stream owns the UI
      // now; stand down and clear our banner.
      if (streaming.value) {
        clearReconnectNotice();
        return false;
      }
      const tail = await fetchPersistedTail(sid, normPrompt);
      // Stop pressed on the reattached turn while this poller was waiting.
      if (isTurnStopped(sid, promptText)) {
        clearReconnectNotice();
        ensureStoppedMarker(promptText);
        return false;
      }
      if (tail && tail.matched && tail.answered) {
        if (!isVisible() || streaming.value) return false;
        if (!(await reloadSessionTranscript(sid, true))) return false;
        recovered = true;
        window.__trackAppInsightsEvent?.("chat.stream.recovered", {
          sessionId: sid,
          streamId,
          polled: String(bannerShown),
        });
        // Refinement: the persisted text may still be mid-turn narration. Keep
        // watching briefly; repaint whenever it grows, stop once stable.
        let lastLen = tail.ansLen;
        let stable = 0;
        const refineDeadline = Date.now() + 60000;
        while (Date.now() < refineDeadline && stable < 3) {
          await new Promise((r) => setTimeout(r, 4000));
          if (!isVisible() || streaming.value) break;
          const t2 = await fetchPersistedTail(sid, normPrompt);
          if (!t2 || !t2.matched) break;
          if (t2.ansLen !== lastLen) {
            lastLen = t2.ansLen;
            stable = 0;
            await reloadSessionTranscript(sid, true);
          } else {
            stable++;
          }
        }
        return true;
      }
      const terminal = await fetchTerminalRecoveryState(sid, tail);
      if (terminal) {
        if (!isVisible() || streaming.value) return false;
        clearReconnectNotice();
        if (!transcriptEndsWithNoAnswerMarker())
          messages.value.push({
            role: "system",
            content: terminal.text,
            terminalStatus: terminal.status,
            failure: terminal.failure,
          });
        return false;
      }
      // Still generating — show the (single, deduped) banner while the user is
      // looking. If they've navigated away, stand down (their view is theirs).
      if (!isVisible() || isTurnStopped(sid, promptText)) return false;
      setReconnectNotice();
      bannerShown = true;
      await new Promise((r) => setTimeout(r, pollMs));
      pollMs = Math.min(pollMs + 1000, 10000);
    }
    // Deadline hit without an answer landing. If the user is still on this
    // conversation and it's genuinely still unanswered, replace the banner with
    // an actionable retry instead of a dead "Reconnecting…" banner or silent
    // blank. Re-sync auth + sidebar — a server restart can invalidate the
    // session while the UI still shows "connected".
    if (isVisible()) {
      clearReconnectNotice();
      const msgs = messages.value;
      let lastUserIdx = -1;
      for (let i = msgs.length - 1; i >= 0; i--) {
        if (msgs[i].role === "user") {
          lastUserIdx = i;
          break;
        }
      }
      let resolved = false;
      for (let i = lastUserIdx + 1; i < msgs.length; i++) {
        const m = msgs[i];
        if (
          assistantTurnHasOutput(m) ||
          (m.role === "assistant" &&
            String(m.content).includes("Connection lost"))
        ) {
          resolved = true;
          break;
        }
      }
      if (lastUserIdx >= 0 && !resolved) {
        messages.value = [
          ...messages.value,
          {
            role: "assistant",
            content:
              "**Connection lost** — the answer took longer than expected or the connection dropped. Your conversation is saved and may still finish; retry if it doesn't appear.",
            followUp: { label: "Retry last question", prompt: promptText },
          },
        ];
        window.__trackAppInsightsEvent?.("chat.stream.recoverTimeout", {
          sessionId: sid,
          streamId,
        });
        checkAzureStatus();
        loadSessions();
      }
    }
  } catch (e) {
    window.__trackAppInsightsException?.(e, {
      source: "tryRecoverPersistedAnswer",
      sessionId: sid,
    });
  } finally {
    if (reconcilingSid === sid) reconcilingSid = null;
    // Belt-and-braces: never leave an orphaned banner behind on ANY exit path
    // (early return, recovery, timeout, throw). Only touch the view if this turn
    // is still the one on screen — don't clear a conversation the user swapped
    // to. (On recovery, reloadSessionTranscript already rebuilt the list.)
    if (!recovered && isVisible()) clearReconnectNotice();
  }
  return recovered;
}

// Watches a client stream that SHOULD still be running after the tab returns
// to the foreground. If the server's persisted transcript already contains the
// answer for the in-flight prompt but the client stream still hasn't delivered
// it one confirm-tick later, the connection died silently while the tab was
// frozen (no rejection ever fired) — abort it with the reconcile flag so the
// send() catch recovers the persisted answer immediately. Driven purely by
// SERVER state; a healthy stream that is merely slow never trips it because
// its answer isn't persisted until generation completes — at which point a
// healthy stream finishes within a tick anyway.
function startZombieProbe(sid) {
  const state = activeStreams.get(sid);
  if (!state) return;
  const token = ++state.probeVersion;
  let confirmed = false;
  const tick = async () => {
    if (activeStreams.get(sid) !== state || token !== state.probeVersion)
      return;
    if (!runningSessions.has(sid)) return; // stream ended naturally — done
    const normPrompt = normText(state.prompt);
    const tail = await fetchPersistedTail(sid, normPrompt);
    if (
      activeStreams.get(sid) !== state ||
      token !== state.probeVersion ||
      !runningSessions.has(sid)
    )
      return;
    if (tail && tail.matched && tail.answered) {
      if (confirmed) {
        // Answer on disk, stream still hanging one tick later → zombie.
        window.__trackAppInsightsEvent?.("chat.stream.zombieRecover", {
          sessionId: sid,
        });
        state.reconcileAbort = true;
        try {
          state.controller.abort();
        } catch {}
        return;
      }
      confirmed = true;
    } else {
      confirmed = false;
    }
    window.setTimeout(tick, 4000);
  };
  window.setTimeout(tick, 4000);
}

const hoveredTool = ref(null);
const collapsedSections = reactive({
  subs: true,
  crawl: true,
  walk: true,
  run: true,
  playbookRoot: true,
  pb_crawl: true,
  pb_walk: true,
  pb_run: true,
  pb_playbook: true,
  // Maturity cards default to expanded after scoring
  cm_crawl: false,
  cm_walk: false,
  cm_run: false,
  cm_playbook: false,
});
function toggleSection(key) {
  collapsedSections[key] = !collapsedSections[key];
}
const expandedMaturityDetails = reactive(new Set());
function maturityDetailKey(level, id) {
  return `${level}:${id}`;
}
function toggleMaturityDetail(level, id) {
  const key = maturityDetailKey(level, id);
  if (expandedMaturityDetails.has(key)) {
    expandedMaturityDetails.delete(key);
  } else {
    expandedMaturityDetails.add(key);
  }
}
const buildSha = ref("");
const buildNumber = ref("0");
const buildBranch = ref("");
const sidebarOpen = ref(true);
const mobileSidebarOpen = ref(false);
const menuButton = ref(null);
const navigationMedia = window.matchMedia("(max-width: 900px)");
const compactLayout = ref(navigationMedia.matches);
const sidebarVisible = computed(() =>
  compactLayout.value ? mobileSidebarOpen.value : sidebarOpen.value,
);
// Desktop keeps Sessions and Jobs above Agent activity, even while idle.
const showAgentPane = computed(
  () => allToolCalls.value.length > 0 || streaming.value,
);
const railOpen = computed(() => !compactLayout.value || showAgentPane.value);

// An answer's call count opens Agent activity at its question: in the rail on
// wide screens, as a sheet over the chat on phones, where the rail is hidden.
// Escape, the backdrop or the close button dismisses the sheet and returns
// focus to the count that opened it.
const evidenceOverlay = ref(false);
const evidenceOverlayOpen = computed(
  () => compactLayout.value && evidenceOverlay.value && showAgentPane.value,
);
const agentRailCloseButton = ref(null);
let evidenceTrigger = null;
watch(compactLayout, (compact) => {
  if (!compact) evidenceOverlay.value = false;
});

function closeAgentRail() {
  if (!evidenceOverlayOpen.value) return;
  evidenceOverlay.value = false;
  evidenceTrigger?.focus?.();
  evidenceTrigger = null;
}

// The calls behind an answer are its question's group; only the last message
// of a turn shows the count.
function answerEvidence(index) {
  const list = messages.value;
  if (list[index + 1]?.role === "assistant") return null;
  const question = list.slice(0, index).findLastIndex((m) => m.role === "user");
  const key = question >= 0 ? `q-${question}` : "q-start";
  return toolGroups.value.find((group) => group.key === key) || null;
}

async function openEvidence(index, event) {
  const group = answerEvidence(index);
  if (!group) return;
  toolGroupOpen.set(group.key, true);
  if (compactLayout.value) {
    evidenceTrigger = event?.currentTarget || null;
    evidenceOverlay.value = true;
  }
  await nextTick();
  document
    .querySelector(`.tools-sidebar [data-group-key="${group.key}"]`)
    ?.scrollIntoView({ block: "start" });
  if (compactLayout.value) agentRailCloseButton.value?.focus();
}
// One open "⋯" menu at a time for scheduled job rows. It renders at the page
// root with fixed coordinates (the compact menu's transform would otherwise
// offset it, and the job list's scroll area would clip it); a click
// elsewhere, Escape, a resize or scrolling the navigation closes it.
const openJobMenuId = ref(null);
const jobMenuStyle = ref({});
const JOB_MENU_WIDTH = 176;
const JOB_MENU_HEIGHT = 176;
function toggleJobMenu(id, event) {
  if (openJobMenuId.value === id) {
    openJobMenuId.value = null;
    return;
  }
  const rect = event?.currentTarget?.getBoundingClientRect?.();
  if (rect) {
    const left = Math.max(
      8,
      Math.min(rect.right - JOB_MENU_WIDTH, window.innerWidth - JOB_MENU_WIDTH - 8),
    );
    const below = rect.bottom + 4;
    const top =
      below + JOB_MENU_HEIGHT > window.innerHeight - 8
        ? Math.max(8, rect.top - 4 - JOB_MENU_HEIGHT)
        : below;
    jobMenuStyle.value = { top: `${top}px`, left: `${left}px` };
  }
  openJobMenuId.value = id;
}
function closeJobMenu() {
  openJobMenuId.value = null;
}
function closeJobMenuOnOutsideClick() {
  if (openJobMenuId.value) openJobMenuId.value = null;
}
function closeJobMenuOnNavigationScroll(event) {
  // The job list scrolls in the navigation on phones and in the rail on wide
  // screens; either way the open menu would no longer sit at its row.
  const target = event.target;
  if (
    openJobMenuId.value &&
    target instanceof Node &&
    (document.getElementById("chat-navigation")?.contains(target) ||
      document.querySelector(".tools-sidebar")?.contains(target))
  )
    openJobMenuId.value = null;
}
onMounted(() => {
  document.addEventListener("click", closeJobMenuOnOutsideClick);
  document.addEventListener("scroll", closeJobMenuOnNavigationScroll, true);
  window.addEventListener("resize", closeJobMenuOnOutsideClick);
});
onBeforeUnmount(() => {
  document.removeEventListener("click", closeJobMenuOnOutsideClick);
  document.removeEventListener("scroll", closeJobMenuOnNavigationScroll, true);
  window.removeEventListener("resize", closeJobMenuOnOutsideClick);
});
function updateNavigationLayout(event) {
  compactLayout.value = event.matches;
  mobileSidebarOpen.value = false;
}
function closeMobileSidebar() {
  if (!compactLayout.value || !mobileSidebarOpen.value) return;
  mobileSidebarOpen.value = false;
  menuButton.value?.focus();
}
function toggleSidebar() {
  if (compactLayout.value) {
    mobileSidebarOpen.value = !mobileSidebarOpen.value;
  } else {
    sidebarOpen.value = !sidebarOpen.value;
  }
}
const plusMenuOpen = ref(false);
const availableModels = ref(["gpt-6.1-terra"]);
const selectedModel = ref("gpt-6.1-terra");

// Auth loading state
const authLoading = ref(""); // "" | "github" | "azure"

// GitHub connection state: a sign-in of its own, independent of Azure, offered only where the deployment has it.
const gitHubConfigured = ref(false);
const gitHubConnected = ref(false);
const gitHubLogin = ref("");
const gitHubScopes = ref("");
const gitHubError = ref(false);

// Azure connection state
const azureConnected = ref(false);
const azureUserEmail = ref("");
const azureSubscriptions = ref([]);
const azureManagementGroups = ref([]);
const azureApis = ref([]);
const graphEnabled = ref(false);
const licensesEnabled = ref(false);
const chargebackEnabled = ref(false);
const logAnalyticsEnabled = ref(false);
const storageEnabled = ref(false);
const copilotCostEnabled = ref(false);
const copilotChangesEnabled = ref(false);
const tenantId = ref("");
const tenantBoxOpen = ref(false);
const tenantInvalid = ref(false);
const availableTenants = ref([]);
const currentTenantId = ref("");
const showTenantSwitcher = ref(false);
const tenantError = ref(false);
const accessCard = ref(null);
const consentReturn = ref(null);
const consentStorageKey = "finops_consent_attempt";
let consentAttempt = null;
let returningBaseSignIn = false;
let reviewedConsent = null;
const answerReady = ref(false);
function viewLatest() {
  if (answerReady.value) window.__trackAppInsightsEvent?.("chat.answer.view", {
    sessionId: currentSessionId.value || "",
  });
  answerReady.value = false;
  forceScrollToBottom(true);
}
const subscriptionsOpen = ref(false);
const clearing = ref(false);

// ── Owner-bound multi-session state ─────────────────────────────
// `sessions` mirrors the server's view of the user's saved conversations.
// `currentSessionId` is the one the next /api/chat request will hit. The
// backend echoes it back as the first SSE event of every chat so we always
// stay in sync even if the user clicked a row mid-stream.
const sessions = ref([]);
const currentSessionId = ref(null);
const deletingSessions = reactive(new Set());
const sessionDeleteError = ref("");
const deletedSessionIds = new Set();
const unlistedSessionIds = new Set();
let sessionsRefresh = 0;

async function loadSessions() {
  const refresh = ++sessionsRefresh;
  try {
    const res = await fetch("/api/sessions", { credentials: "same-origin" });
    if (!res.ok) return;
    const data = await res.json();
    if (refresh !== sessionsRefresh) return;
    const refreshed = Array.isArray(data.sessions)
      ? data.sessions.filter((session) => !deletedSessionIds.has(session.id))
      : [];
    const refreshedIds = new Set(refreshed.map((session) => session.id));
    for (const id of refreshedIds) unlistedSessionIds.delete(id);
    for (const session of sessions.value) {
      // A list snapshot can predate the session event. Keep its new row until
      // the server has listed it, not just until the answer finishes.
      if (
        !deletedSessionIds.has(session.id) &&
        (deletingSessions.has(session.id) || unlistedSessionIds.has(session.id)) &&
        !refreshedIds.has(session.id)
      )
        refreshed.push(session);
    }
    sessions.value = refreshed;
    // Only adopt the server's notion of "current" when the client has none.
    // Otherwise a periodic refresh would yank the user out of the session
    // they explicitly selected.
    if (data.currentSessionId && currentSessionId.value == null) {
      currentSessionId.value = data.currentSessionId;
    }
  } catch {
    /* network blip — keep prior list */
  }
  // Piggyback: jobs status refreshes on the same cadence as the sidebar
  // (mount + after every turn) — no dedicated poll loop needed.
  loadJobs();
}

// A conversation appears in Chats as soon as its turn starts, named by its
// question until the title generated from it arrives (session_title). Returns
// whether the row now shows the question.
function showRunningConversation(id, question) {
  const updated = withQuestionTitle(sessions.value, id, question);
  if (!updated) return false;
  if (!sessions.value.some((session) => session.id === id))
    unlistedSessionIds.add(id);
  sessions.value = updated;
  return true;
}

// ── Scheduled jobs (Entra-only) ───────────────────────────────
// A job = prompt + cadence, executed by the backend JobScheduler inside a
// dedicated conversation (the job row opens it like any other session).
const jobs = ref([]);
const newJobOpen = ref(false);
const newJobName = ref("");
const newJobPrompt = ref("");
const newJobInterval = ref(1440);
const newJobRunNow = ref(true);
// Non-null when the modal is in EDIT mode (id of the job being edited).
const editingJobId = ref(null);
const jobBusy = ref(false);
const jobError = ref("");
// Collapsible panes — each of the three sidebar sections (Agent /
// Conversations / Scheduled jobs) can be collapsed to its header so the
// remaining pane(s) get all the vertical space (focus mode). Sticky per pane.
function loadPaneCollapsed(key) {
  try {
    return localStorage.getItem(`finops.paneCollapsed.${key}`) === "1";
  } catch {
    return false;
  }
}
const agentCollapsed = ref(loadPaneCollapsed("agent"));
const sessionsCollapsed = ref(loadPaneCollapsed("sessions"));
// Start collapsed on every visit, regardless of an earlier saved pane state.
const promptsCollapsed = ref(true);
const jobsCollapsed = ref(
  (() => {
    try {
      // migrate the older single-pane key if present
      return (
        localStorage.getItem("finops.paneCollapsed.jobs") === "1" ||
        localStorage.getItem("finops.jobsCollapsed") === "1"
      );
    } catch {
      return false;
    }
  })(),
);
function togglePane(key) {
  const map = {
    agent: agentCollapsed,
    sessions: sessionsCollapsed,
    jobs: jobsCollapsed,
    prompts: promptsCollapsed,
  };
  const r = map[key];
  r.value = !r.value;
  if (key === "prompts") return;
  try {
    localStorage.setItem(`finops.paneCollapsed.${key}`, r.value ? "1" : "0");
  } catch {}
}
function toggleJobsPane() {
  togglePane("jobs");
}
const selectedTemplate = ref("");
function applyTemplate(t) {
  selectedTemplate.value = t.label;
  if (t.retryLast) {
    const lastQuestion = [...messages.value]
      .reverse()
      .find((m) => m.role === "user" && String(m.content || "").trim());
    const question = String(lastQuestion?.content || "").trim();
    newJobName.value = question ? `Retry: ${question}`.slice(0, 60) : t.name;
    newJobPrompt.value = question
      ? `Retry this question using fresh live data, and report what changed since the previous run: ${question}`
      : t.prompt;
  } else {
    newJobName.value = t.name;
    newJobPrompt.value = t.prompt;
  }
  newJobInterval.value = t.interval;
  nextTick(autosizeJobPrompt);
}
// Cadence pills for the create-job modal.
const JOB_FREQUENCIES = [
  { v: 15, l: "Every 15 min" },
  { v: 60, l: "Hourly" },
  { v: 1440, l: "Daily" },
  { v: 10080, l: "Weekly" },
];
// Custom-cadence bounds — mirror the backend (1 min floor = scheduler tick, 30 day ceiling).
const MIN_INTERVAL = 1;
const MAX_INTERVAL = 43200;
const jobIntervalValid = computed(() => {
  const n = newJobInterval.value;
  return Number.isFinite(n) && n >= MIN_INTERVAL && n <= MAX_INTERVAL;
});
const jobPromptEl = ref(null);
// Auto-grow the prompt textarea so the FULL prompt is always visible — no
// inner scrollbar. Runs on typing, on template apply, and on modal open
// (the modal body scrolls if a very long prompt exceeds the sheet height).
function autosizeJobPrompt() {
  const el = jobPromptEl.value;
  if (!el) return;
  el.style.height = "auto";
  el.style.height = el.scrollHeight + 2 + "px";
}
const jobOutcomeLabel = (j) => ({
  failed: "failed", error: "failed", blocked: "blocked", partial: "partial",
})[j.lastStatus];
const jobNeedsUser = (j) =>
  !!jobOutcomeLabel(j) ||
  j.lastStatus === "auth_expired" ||
  j.lastStatus === "action_required";
// Display order for a long list: running first, then anything failing (needs
// the user), then armed jobs by soonest next run, then paused/expired.
const sortedJobs = computed(() => {
  const rank = (j) => {
    if (j.running) return 0;
    if (jobNeedsUser(j)) return 1;
    if (j.enabled) return 2;
    return 3;
  };
  return [...jobs.value].sort((a, b) => {
    const r = rank(a) - rank(b);
    if (r !== 0) return r;
    if (rank(a) === 2)
      return new Date(a.nextRunUtc || 0) - new Date(b.nextRunUtc || 0);
    return new Date(b.lastRunUtc || 0) - new Date(a.lastRunUtc || 0);
  });
});
const activeJobsCount = computed(
  () => jobs.value.filter((j) => j.enabled).length,
);
const attentionJobsCount = computed(
  () => jobs.value.filter(jobNeedsUser).length,
);
// Live clock for the "next in X min" countdowns — a 30 s ticker the template
// reads through formatUntil() so countdowns stay fresh without any list churn.
const nowTick = ref(Date.now());
let jobsTickTimer = null;
let jobsPollTimer = null;

async function loadJobs() {
  if (!azureConnected.value) {
    jobs.value = [];
    return;
  }
  try {
    const res = await fetch("/api/jobs", { credentials: "same-origin" });
    if (!res.ok) return;
    const data = await res.json();
    jobs.value = Array.isArray(data.jobs) ? data.jobs : [];
  } catch {
    /* network blip — keep prior list */
  }
}

function openNewJob() {
  jobError.value = "";
  editingJobId.value = null;
  selectedTemplate.value = "";
  // Start from a clean slate — otherwise a cancelled edit would leak its
  // name/prompt/cadence into the fresh "New job" form.
  newJobName.value = "";
  newJobPrompt.value = "";
  newJobInterval.value = 1440;
  newJobRunNow.value = true;
  jobsCollapsed.value = false;
  newJobOpen.value = true;
  // Land the cursor in the prompt — the one field that matters — and size it
  // to whatever content is already there (e.g. reopening with a draft).
  nextTick(() => {
    jobPromptEl.value?.focus();
    autosizeJobPrompt();
  });
}

// Close the modal and clear edit state so the next open starts clean.
function closeJobModal() {
  newJobOpen.value = false;
  editingJobId.value = null;
  jobError.value = "";
}

// Open the SAME modal prefilled to edit an existing job.
function editJob(j) {
  jobError.value = "";
  editingJobId.value = j.id;
  selectedTemplate.value = "";
  newJobName.value = j.name || "";
  newJobPrompt.value = j.prompt || "";
  newJobInterval.value = j.intervalMinutes || 1440;
  // Default OFF for edits — a normal edit shouldn't trigger a run; the user
  // opts in when they want to run the job right after saving.
  newJobRunNow.value = false;
  jobsCollapsed.value = false;
  newJobOpen.value = true;
  nextTick(() => {
    jobPromptEl.value?.focus();
    autosizeJobPrompt();
  });
}

async function createJob() {
  if (!newJobPrompt.value.trim() || jobBusy.value || !jobIntervalValid.value)
    return;
  jobBusy.value = true;
  jobError.value = "";
  try {
    // EDIT mode — PATCH the existing job (name / prompt / cadence).
    if (editingJobId.value) {
      const res = await fetch(
        `/api/jobs/${encodeURIComponent(editingJobId.value)}`,
        {
          method: "PATCH",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({
            name: newJobName.value.trim() || undefined,
            prompt: newJobPrompt.value.trim(),
            intervalMinutes: Math.round(newJobInterval.value),
          }),
        },
      );
      const data = await res.json().catch(() => ({}));
      if (!res.ok) {
        jobError.value = data.error || "Failed to save changes.";
        return;
      }
      const jobId = editingJobId.value;
      const runAfterSave = newJobRunNow.value;
      newJobOpen.value = false;
      editingJobId.value = null;
      newJobName.value = "";
      newJobPrompt.value = "";
      newJobInterval.value = 1440;
      window.__trackAppInsightsEvent?.("jobs.edited", {
        ranAfter: String(runAfterSave),
      });
      // "Run now after saving" — fire an immediate run of the just-edited job.
      if (runAfterSave && jobId) {
        try {
          await fetch(`/api/jobs/${encodeURIComponent(jobId)}/run`, {
            method: "POST",
          });
        } catch {}
        // Open the run's conversation once its session exists (also refreshes
        // the jobs list as it polls).
        watchJobRunAndOpen(jobId);
        return;
      }
      await loadJobs();
      return;
    }
    const res = await fetch("/api/jobs", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        name: newJobName.value.trim() || undefined,
        prompt: newJobPrompt.value.trim(),
        intervalMinutes: Math.round(newJobInterval.value),
        runImmediately: newJobRunNow.value,
      }),
    });
    const data = await res.json().catch(() => ({}));
    if (!res.ok) {
      jobError.value = data.error || "Failed to create job.";
      return;
    }
    const jobId = data.id;
    const runImmediately = newJobRunNow.value;
    newJobOpen.value = false;
    newJobName.value = "";
    newJobPrompt.value = "";
    newJobInterval.value = 1440;
    window.__trackAppInsightsEvent?.("jobs.created", {
      intervalMinutes: String(data.intervalMinutes || ""),
    });
    await loadJobs();
    if (runImmediately && jobId) {
      // Match the explicit ▶ and edit+run-now paths: creation already started
      // the background run server-side, so follow its session as soon as the
      // scheduler assigns one and refresh until the first answer lands.
      watchJobRunAndOpen(jobId);
    }
  } finally {
    jobBusy.value = false;
  }
}

async function toggleJob(j) {
  const wasPaused = !j.enabled;
  try {
    const res = await fetch(`/api/jobs/${encodeURIComponent(j.id)}/toggle`, {
      method: "POST",
    });
    // Resuming can be rejected by the active-jobs cap — surface it on the row
    // instead of silently leaving the job paused. Nothing changed server-side,
    // so skip the list refresh (which would wipe the transient message).
    if (!res.ok) {
      if (wasPaused) {
        const data = await res.json().catch(() => ({}));
        j._toggleErr =
          data.error || "Couldn't resume — max active jobs reached.";
        setTimeout(() => {
          j._toggleErr = null;
        }, 3200);
      }
      return;
    }
  } catch {
    return;
  }
  loadJobs();
}

async function runJobNow(j) {
  if (j.running) return;
  // Optimistic: pulse the row green immediately — the 1.5 s refresh confirms
  // the real state from the server (and reverts if the run couldn't start).
  j.running = true;
  try {
    await fetch(`/api/jobs/${encodeURIComponent(j.id)}/run`, {
      method: "POST",
    });
    window.__trackAppInsightsEvent?.("jobs.runNow", { jobId: j.id });
  } catch {}
  // Open the run's conversation as soon as its session exists, then keep the
  // transcript fresh until the run lands — so the user can see the session
  // instead of having to hunt for the row.
  watchJobRunAndOpen(j.id);
}

// After a run is triggered, the job's dedicated session is created within a few
// seconds. Poll the jobs list until it appears, open that conversation once,
// then refresh its transcript (background runs don't stream to the chat SSE)
// until the run finishes — so the run's answer shows up on its own. Stops if
// the user navigates to a different conversation (never yanks them back).
async function watchJobRunAndOpen(jobId) {
  let opened = false;
  const initiatingEpoch = viewEpoch;
  const initiatingSessionId = currentSessionId.value;
  for (let i = 0; i < 10; i++) {
    await new Promise((r) => setTimeout(r, i === 0 ? 700 : 1500));
    await loadJobs();
    const fresh = jobs.value.find((x) => x.id === jobId);
    if (!fresh || !fresh.sessionId) continue;
    if (!opened) {
      if (
        viewEpoch !== initiatingEpoch ||
        currentSessionId.value !== initiatingSessionId
      )
        return;
      if (!(await selectSession(fresh.sessionId))) return;
      loadSessions();
      opened = true;
    } else if (currentSessionId.value === fresh.sessionId) {
      await reloadSessionTranscript(fresh.sessionId);
    } else {
      return; // user moved to another conversation — stop refreshing
    }
    if (!fresh.running) return; // run finished — transcript now has the answer
  }
}

async function deleteJob(j) {
  // Immediate delete by design — no confirm dialog, and OPTIMISTIC: the row
  // disappears right away. If the server call fails, the next loadJobs()
  // refresh brings it back (rare) — far better than a × that appears dead.
  jobs.value = jobs.value.filter((x) => x.id !== j.id);
  try {
    const res = await fetch(`/api/jobs/${encodeURIComponent(j.id)}`, {
      method: "DELETE",
    });
    if (!res.ok && res.status !== 404)
      window.__trackAppInsightsEvent?.("jobs.deleteFailed", {
        status: String(res.status),
      });
  } catch {}
  loadJobs();
}

function openJob(j) {
  if (j.sessionId) {
    selectSession(j.sessionId);
    return;
  }
  // Never ran yet — there's no conversation to open, so show the job's details
  // in the edit sheet. A row click must always do something visible; the old
  // inline nudge was too subtle and read as "nothing happens".
  editJob(j);
}

function jobCadenceLabel(j) {
  const m = j.intervalMinutes;
  switch (m) {
    case 15:
      return "15 min";
    case 60:
      return "hourly";
    case 1440:
      return "daily";
    case 10080:
      return "weekly";
  }
  // Custom cadence — format to the largest whole unit for readability.
  if (m % 1440 === 0) return `every ${m / 1440} d`;
  if (m % 60 === 0) return `every ${m / 60} h`;
  return `every ${m} min`;
}



// Hover tooltip for a job row: last result (or the prompt) + run count.
function jobTooltip(j) {
  const base = j.lastSummary || j.prompt || "";
  return j.runCount
    ? `${base}\n\n${j.runCount} run${j.runCount === 1 ? "" : "s"} so far`
    : base;
}

// The job that owns the conversation currently in view (null for normal chats).
const currentJob = computed(
  () =>
    jobs.value.find(
      (j) => j.sessionId && j.sessionId === currentSessionId.value,
    ) || null,
);

// Conversations pane shows CHATS only — a job's run log lives under its job
// row (deleting it there as a "conversation" left the job pointing at a dead
// session). If the job is deleted, its session stops matching and reappears
// here, so run history is never lost.
const chatSessions = computed(() =>
  sessions.value.filter((s) => !jobs.value.some((j) => j.sessionId === s.id)),
);

// The chat list groups conversations by last activity; a search box appears
// once the list is long enough to need one.
const CHAT_SEARCH_THRESHOLD = 5;
const chatSearch = ref("");
const chatGroups = computed(() =>
  groupChats(chatSessions.value, chatSearch.value),
);

// While a JOB conversation is in view, keep it live: scheduled runs land in
// the persisted transcript server-side with no SSE to this browser, so
// without this the view silently freezes while runs pile up on disk.
// Every tick: (a) if a run is mid-flight, attachToServerTurn shows the
// "scheduled run in progress" pill and reloads on completion; (b) if a run
// finished BETWEEN ticks, catch up when the persisted transcript has more
// messages than the view. Guarded against overlap; paused while streaming.
let jobFollowTimer = null;
let jobFollowBusy = false;
watch(
  () => currentJob.value?.id ?? null,
  (jobId) => {
    if (jobFollowTimer) {
      clearInterval(jobFollowTimer);
      jobFollowTimer = null;
    }
    if (!jobId) return;
    jobFollowTimer = setInterval(async () => {
      const j = currentJob.value;
      if (!j || streaming.value || jobFollowBusy) return;
      jobFollowBusy = true;
      try {
        await attachToServerTurn(j.sessionId);
        const m = await fetch(
          `/api/sessions/${encodeURIComponent(j.sessionId)}/messages`,
        );
        if (m.ok) {
          const count = ((await m.json()).messages || []).length;
          if (
            count > messages.value.length &&
            currentSessionId.value === j.sessionId &&
            !streaming.value
          ) {
            await reloadSessionTranscript(j.sessionId);
          }
        }
      } catch {
        /* transient — next tick retries */
      } finally {
        jobFollowBusy = false;
      }
    }, 7000);
  },
);
onBeforeUnmount(() => {
  if (jobFollowTimer) clearInterval(jobFollowTimer);
});

// One-click asks for a job conversation — pre-written prompts against the
// run history that lives in this thread.
function askJobQuick(kind) {
  if (streaming.value) return;
  input.value =
    kind === "deck"
      ? "Build an executive HTML presentation from this job's run history: the trend across runs, key numbers, anomalies, and recommended actions."
      : "Summarize the trend across all runs of this job so far: what changed, what stayed flat, and anything that needs attention. Keep it short.";
  send();
}

async function newSession() {
  if (clearing.value) return null;
  dismissAccess();
  const previousSessionId = currentSessionId.value;
  viewEpoch++;
  // Note: we do NOT abort an in-flight stream here. If another session is
  // running in the background, let it keep running — the SSE handlers will
  // detect that the user has navigated away and stop writing to the UI.
  clearing.value = true;
  messages.value = [];
  streamBuffer.value = "";
  streamFailure.value = null;
  streamFollowUp.value = null;
  resetStreamActivity();
  // Supersede any active-turn poller tied to the conversation the user is
  // leaving, without cancelling the server-side turn itself.
  serverTurnPollToken++;
  serverTurn.value = null;
  clearNotice();
  // Drop only THIS view's live buckets (current session + the "__pending__"
  // sentinel) — a session still streaming in the background needs its bucket
  // intact so its tool list is whole when the user switches back.
  perSessionToolCalls.delete(currentSessionId.value || "__pending__");
  perSessionCharts.delete(currentSessionId.value || "__pending__");
  perSessionCoolers.delete(currentSessionId.value || "__pending__");
  perSessionToolCalls.delete("__pending__");
  perSessionCharts.delete("__pending__");
  perSessionCoolers.delete("__pending__");
  await clearAttachments(false);
  activeTools.value = [];
  hoveredTool.value = null;
  expandedMaturityDetails.clear();
  input.value = "";
  disposeMountedCharts();
  maturityScores.crawl = null;
  maturityScores.walk = null;
  maturityScores.run = null;
  maturityScores.playbook = null;
  let createdSessionId = null;
  try {
    const res = await fetch("/api/sessions/new", { method: "POST" });
    if (res.ok) {
      const j = await res.json();
      createdSessionId = j.sessionId || null;
      currentSessionId.value = createdSessionId;
      if (createdSessionId) {
        try {
          sessionStorage.setItem("finops_last_session", createdSessionId);
        } catch {}
      }
    } else {
      setNotice("error", "Couldn't start a new conversation.");
    }
  } catch {
    setNotice("error", "Couldn't start a new conversation.");
  }
  if (!createdSessionId && previousSessionId) {
    currentSessionId.value = previousSessionId;
    await reloadSessionTranscript(previousSessionId);
  }
  await loadSessions();
  clearing.value = false;
  return createdSessionId;
}

async function startNewChat() {
  const created = await newSession();
  if (created && compactLayout.value) {
    mobileSidebarOpen.value = false;
    menuButton.value?.focus();
  }
  return created;
}

async function selectSession(sessionId) {
  if (!sessionId || sessionId === currentSessionId.value) return true;
  viewEpoch++;
  // Allow switching even if another session is streaming in the background;
  // the in-flight SSE handlers will detect the navigation and skip UI writes.
  try {
    const response = await fetch(
      `/api/sessions/${encodeURIComponent(sessionId)}/select`,
      {
        method: "POST",
      },
    );
    if (!response.ok) return false;
  } catch {
    return false;
  }
  currentSessionId.value = sessionId;
  await reloadSessionTranscript(sessionId);
  return true;
}

async function selectSidebarSession(sessionId) {
  dismissAccess();
  const selected = await selectSession(sessionId);
  if (selected && compactLayout.value) mobileSidebarOpen.value = false;
  return selected;
}

// Fetch the persisted transcript for a session and replay it into the view
// (messages, tool calls, charts, maturity scores). Unlike selectSession this
// does NOT guard against the already-current session — the background-tab
// recovery path reloads the CURRENTLY-active session after a severed stream.
async function reloadSessionTranscript(sessionId, recovering = false) {
  const epoch = viewEpoch;
  const stillCurrent = () => epoch === viewEpoch &&
    (!currentSessionId.value || sessionId === currentSessionId.value);
  // Fetch the persisted transcript from the server and replay it so the user
  // sees their actual past messages and tool calls — not a placeholder.
  // Wipe transient view-scoped UI refs (intent ticker, partial text buffer,
  // follow-up CTA) so nothing from the previous view leaks. Do NOT touch
  // perSessionToolCalls / perSessionCharts — those are keyed by sessionId
  // and a still-streaming background session needs its bucket intact so the
  // tool list is whole when the user switches back.
  streamFollowUp.value = null;
  streamBuffer.value = "";
  streamFailure.value = null;
  resetStreamActivity();
  // A fresh view starts with no transient status pill — attachToServerTurn
  // re-sets it below if a server-side turn is genuinely still running.
  clearNotice();
  activeTools.value = [];
  hoveredTool.value = null;
  try {
    const res = await fetch(
      `/api/sessions/${encodeURIComponent(sessionId)}/messages`,
    );
    if (!stillCurrent()) return false;
    if (res.ok) {
      const j = await res.json();
      if (!stillCurrent() || (recovering && streaming.value)) return false;
      sessionChanges.set(sessionId, []);
      for (const change of j.pendingChanges || [])
        rememberChange(sessionId, change);
      sessionConsentActions.set(
        sessionId,
        allowedConsentActions(j.consentActions),
      );
      const restored = (j.messages || []).map((m) => {
        // Re-derive the follow-up buttons from the persisted SuggestFollowUp
        // tool result — live turns keep them on the committed message, so a
        // restored transcript should too (last successful call wins).
        let followUp = null;
        for (const tc of m.toolCalls || []) {
          if (tc.name === "SuggestFollowUp" && tc.result) {
            try {
              const fu = JSON.parse(tc.result);
              if (fu.label && fu.prompt) followUp = fu;
            } catch {}
          }
        }
        const failure =
          m.terminalStatus && m.terminalStatus !== "stopped"
            ? describeTurnFailure(m.content, m.terminalStatus)
            : null;
        return {
          role: m.role,
          content: failure?.text || m.content || "",
          thinking: m.role === "assistant" ? m.thinking || null : null,
          thinkingOpen: false,
          terminalStatus: m.terminalStatus,
          failure,
          toolCalls: (m.toolCalls || []).map((tc) => ({
            id: tc.id,
            tool: tc.name,
            args: tc.args || "",
            result: tc.result || null,
            error: tc.error || null,
            coverage: toolCoverage(tc),
            intent: tc.intent || "",
            durationMs: Number.isFinite(tc.durationMs) ? tc.durationMs : null,
            done: true,
            expanded: false,
          })),
          charts: m.charts || [],
          artifacts: m.artifacts ?? [
            ...(m.html ? [{ ...m.html, type: "html_ready" }] : []),
            ...(m.script ? [{ ...m.script, type: "script_ready" }] : []),
          ],
          feedback:
            m.role === "assistant" && (m.feedback === "up" || m.feedback === "down")
              ? m.feedback
              : null,
          followUp,
        };
      });
      console.log(
        "[loadMessages] /messages returned",
        restored.length,
        "messages. roles=",
        restored.map((m) => m.role).join(","),
        "assistant lengths=",
        restored
          .filter((m) => m.role === "assistant")
          .map((m) => m.content.length),
      );
      // If this session is still streaming in the background, drop any
      // trailing assistant message — it is the in-progress turn that the
      // server has already persisted. The live SSE stream will commit the
      // final version on completion. Otherwise the streaming indicator
      // (which renders its own AI avatar) would appear directly below the
      // partial assistant row, producing two stacked AI avatars.
      if (
        runningSessions.has(sessionId) &&
        restored.length &&
        restored[restored.length - 1].role === "assistant"
      ) {
        restored.pop();
      }
      // An empty transcript is just an empty conversation — show the normal
      // empty state (hero + composer), not a pointless "Resumed conversation"
      // pill that then sticks above the first real messages forever.
      // A persisted assistant turn with nothing renderable (stopped or failed
      // before producing text) otherwise replays as a bare avatar bubble, which
      // reads as the app having swallowed the question. Runs after the pop above
      // so a live streaming turn is never affected.
      for (let i = 0; i < restored.length; i++) {
        const m = restored[i];
        if (
          m.role === "assistant" &&
          !(m.content || "").trim() &&
          !(m.charts || []).length &&
          !m.artifacts.length &&
          (!(m.toolCalls || []).length ||
            markerForTurn(sessionId, restored[i - 1], restored, i - 1) ===
              STOPPED_MARKER_TEXT)
        ) {
          restored[i] = {
            ...m,
            role: "system",
            content: markerForTurn(sessionId, restored[i - 1], restored, i - 1),
          };
        }
      }
      // A user turn with no assistant reply after it (aborted, or lost to a
      // restart) otherwise renders as a question the app silently ignored. Walk
      // backwards so each splice can't shift indices we haven't visited. Only
      // interior turns — the trailing one is owned by the recovery path, which
      // may still be legitimately waiting on an answer.
      for (let i = restored.length - 2; i >= 0; i--) {
        if (restored[i].role === "user" && restored[i + 1].role === "user") {
          restored.splice(i + 1, 0, {
            role: "system",
            content: markerForTurn(sessionId, restored[i], restored, i),
          });
        }
      }
      messages.value = restored;

      // Replay any ReportMaturityScore tool calls so the sidebar stars
      // reflect the conversation's last-known scores. Latest call per level wins.
      maturityScores.crawl = null;
      maturityScores.walk = null;
      maturityScores.run = null;
      maturityScores.playbook = null;
      let requestedLevel = null;
      for (const m of restored) {
        if (m.role === "user") requestedLevel = requestedScoreLevel(m.content);
        if (m.role !== "assistant") continue;
        let returnedLevel = null;
        for (const tc of m.toolCalls || []) {
          if (tc.tool !== "ReportMaturityScore" || tc.coverage.state !== "complete") continue;
          let level = null;
          let scoresJson = null;
          // Prefer the SSE marker baked into the tool result.
          const marker =
            typeof tc.result === "string" &&
            tc.result.startsWith("__MATURITY_SCORE__:")
              ? tc.result
              : null;
          if (marker) {
            const rest = marker.slice("__MATURITY_SCORE__:".length);
            const idx = rest.indexOf(":");
            if (idx > 0) {
              level = rest.slice(0, idx).toLowerCase();
              scoresJson = rest.slice(idx + 1);
            }
          }
          if (
            level &&
            ["crawl", "walk", "run", "playbook"].includes(level) &&
            scoresJson
          ) {
            try {
              const arr =
                typeof scoresJson === "string"
                  ? JSON.parse(scoresJson)
                  : scoresJson;
              if (Array.isArray(arr) && arr.length) {
                maturityScores[level] = arr;
                returnedLevel = level;
              }
            } catch {
              setNotice("info", "The saved score could not be read.");
            }
          }
        }
        if (m.content && requestedLevel && requestedLevel !== returnedLevel)
          m.unfinishedScore = requestedLevel;
      }
    } else {
      // Transcript fetch failed — empty view + a transient notice (NOT a
      // message: it must never stick above real content).
      if (!recovering) messages.value = [];
      setNotice("info", "Couldn't load this conversation's history.");
      return false;
    }
  } catch {
    if (!stillCurrent()) return false;
    if (!recovering) messages.value = [];
    setNotice("info", "Couldn't load this conversation's history.");
    return false;
  }

  if (recovering) {
    scrollToBottom();
    answerReady.value = assistantTurnHasOutput(messages.value.at(-1));
  } else {
    forceScrollToBottom();
  }

  // Re-attach: if this session has a turn still running SERVER-side (page was
  // refreshed mid-answer, or the SSE died while the agent kept working), poll
  // until it finishes and then reload the transcript — instead of leaving the
  // user staring at a silent conversation that "doesn't respond".
  attachToServerTurn(sessionId);
  return true;
}

// One poller at a time; superseded by any newer session selection.
let serverTurnPollToken = 0;
function noteServerTurn(sessionId, probe) {
  const turn = serverTurnFromProbe(sessionId, probe);
  if (turn) serverTurn.value = turn;
  else if (serverTurn.value?.sessionId === sessionId) serverTurn.value = null;
}
async function attachToServerTurn(sessionId) {
  const token = ++serverTurnPollToken;
  if (serverTurn.value && serverTurn.value.sessionId !== sessionId)
    serverTurn.value = null;
  const release = () => {
    if (token !== serverTurnPollToken) return;
    clearNotice("working");
    if (serverTurn.value?.sessionId === sessionId) serverTurn.value = null;
  };
  try {
    const r = await fetch(
      `/api/sessions/${encodeURIComponent(sessionId)}/active`,
    );
    if (!r.ok) return release();
    const probe = await r.json();
    if (token !== serverTurnPollToken) return;
    noteServerTurn(sessionId, probe);
    if (!probe.active) return;
    // Job conversations get job wording — "your last question" makes no sense
    // for a background run the user never typed. The transcript strips the
    // "[SCHEDULED JOB RUN…]" prefix, so detect via the owning job instead.
    const isJobRun =
      probe.scheduled === true ||
      currentJob.value?.sessionId === sessionId ||
      messages.value.some(
        (m) =>
          m.role === "user" &&
          String(m.content || "").startsWith("[SCHEDULED JOB RUN"),
      );
    // A bounced send keeps its "this message wasn't sent" notice; the running
    // turn's elapsed time and Stop hint are appended to whichever is shown.
    if (sessionNotice.value?.kind !== "busy")
      setNotice(
        "working",
        isJobRun
          ? "A scheduled run is in progress — its result will appear here when it finishes."
          : "Still working on your last question — the answer will appear here when ready.",
      );
    while (token === serverTurnPollToken) {
      await new Promise((res) => setTimeout(res, 4000));
      if (token !== serverTurnPollToken) return;
      const p = await fetch(
        `/api/sessions/${encodeURIComponent(sessionId)}/active`,
      );
      if (!p.ok) break;
      const still = await p.json();
      if (token !== serverTurnPollToken) return;
      noteServerTurn(sessionId, still);
      if (!still.active) {
        // Turn finished — drop the notice and reload the persisted transcript,
        // unless the user has since opened another conversation.
        clearNotice("working");
        if (currentSessionId.value && currentSessionId.value !== sessionId)
          return;
        await reloadSessionTranscript(sessionId, !isJobRun);
        return;
      }
    }
    // Superseded or fetch failed — never leave the pill or Stop behind.
    release();
  } catch {
    release();
  }
}

// Stop for a turn this tab is not streaming (see serverTurn). Same endpoint
// and the same honesty rule as the live Stop: only a server-confirmed stop
// marks the turn stopped; a turn that finished first shows its real answer.
const stoppingServerTurn = ref(null);
async function stopServerTurn(sessionId) {
  if (stoppingServerTurn.value === sessionId) return;
  stoppingServerTurn.value = sessionId;
  const lastUser = [...messages.value].reverse().find((m) => m.role === "user");
  const prompt = String(lastUser?.content || "");
  let result = null;
  try {
    const r = await fetch("/api/chat/stop", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ sessionId }),
      keepalive: true,
    });
    result = r.ok ? await r.json() : null;
  } catch {
    result = null;
  } finally {
    stoppingServerTurn.value = null;
  }
  window.__trackAppInsightsEvent?.("chat.serverTurn.stop", {
    sessionId,
    stopped: String(result?.stopped === true),
    alreadyCompleted: String(result?.alreadyCompleted === true),
  });
  if (result?.stopped === true || result?.alreadyCompleted === true) {
    if (result.stopped === true && prompt) markTurnStopped(sessionId, prompt);
    serverTurnPollToken++;
    if (serverTurn.value?.sessionId === sessionId) serverTurn.value = null;
    clearNotice("working", "reconnecting", "busy");
    if (currentSessionId.value !== sessionId) return;
    await reloadSessionTranscript(sessionId);
    if (result.stopped === true && prompt) ensureStoppedMarker(prompt);
    return;
  }
  // Not confirmed: the turn may still be finishing. Keep the pollers running
  // so the answer or a terminal state still converges; Stop stays available.
  if (currentSessionId.value === sessionId)
    setNotice(
      "working",
      "⏳ Couldn't confirm the stop yet — the turn may still be finishing.",
    );
}

async function deleteSession(sessionId) {
  if (
    !sessionId ||
    runningSessions.has(sessionId) ||
    deletingSessions.has(sessionId)
  )
    return;

  deletingSessions.add(sessionId);
  sessionDeleteError.value = "";
  try {
    const res = await fetch(`/api/sessions/${encodeURIComponent(sessionId)}`, {
      method: "DELETE",
    });
    if (!res.ok && res.status !== 404) {
      sessionDeleteError.value =
        res.status === 409
          ? "This conversation is still answering. Open it and press Stop, or wait for it to finish, then delete it."
          : "Couldn't delete the conversation. Try again.";
      window.__trackAppInsightsEvent?.("sessions.deleteFailed", {
        status: String(res.status),
      });
      return;
    }

    deletedSessionIds.add(sessionId);
    unlistedSessionIds.delete(sessionId);
    sessions.value = sessions.value.filter((s) => s.id !== sessionId);
    perSessionToolCalls.delete(sessionId);
    perSessionCharts.delete(sessionId);
    perSessionArtifacts.delete(sessionId);
    perSessionCoolers.delete(sessionId);
    sessionConsentActions.delete(sessionId);
    sessionChanges.delete(sessionId);

    if (sessionId === currentSessionId.value) {
      viewEpoch++;
      serverTurnPollToken++;
      currentSessionId.value = null;
      messages.value = [];
      streamFollowUp.value = null;
      clearNotice();
      maturityScores.crawl = null;
      maturityScores.walk = null;
      maturityScores.run = null;
      maturityScores.playbook = null;
      try {
        if (sessionStorage.getItem("finops_last_session") === sessionId)
          sessionStorage.removeItem("finops_last_session");
      } catch {}
    }
  } catch {
    sessionDeleteError.value =
      "Couldn't reach the server. The conversation was not deleted.";
    window.__trackAppInsightsEvent?.("sessions.deleteFailed", {
      status: "network_error",
    });
  } finally {
    deletingSessions.delete(sessionId);
  }
}


// Add-ons collapsible parent + per-row open state + onboarding glow tour
// Defaults to collapsed; the first-login tour expands → animates each row → collapses again.
const addonsOpen = ref(false);
const addonRowsOpen = ref([false, false, false, false, false, false]);
const glowingRow = ref(-1);

// One-time onboarding tour: when user first connects, briefly open each
// add-on row (with a glow) so they discover the click-to-expand UI, then
// collapse the whole parent so only the email + "Add scopes" toggle remain.
// Runs once per browser (localStorage). To force-replay: localStorage.removeItem('addons-tour-shown')
async function runAddonsTour() {
  if (localStorage.getItem("addons-tour-shown")) return;
  await new Promise((r) => setTimeout(r, 900));
  addonsOpen.value = true;
  for (let i = 0; i < addonRowsOpen.value.length; i++) {
    glowingRow.value = i;
    addonRowsOpen.value[i] = true;
    await new Promise((r) => setTimeout(r, 1400));
    addonRowsOpen.value[i] = false;
    glowingRow.value = -1;
    await new Promise((r) => setTimeout(r, 300));
  }
  // Final beat — let the user see the full collapsed list, then minimise
  // the parent so the sidebar shows just the email + "Add scopes" toggle.
  await new Promise((r) => setTimeout(r, 700));
  addonsOpen.value = false;
  // Mark as shown only after the tour completes successfully so partial
  // runs (e.g. user navigates away mid-tour) replay on next visit.
  localStorage.setItem("addons-tour-shown", "1");
}

// Click on a scope row: just toggle the details panel.
// Adding the scope is done via the explicit "Add scope" button inside.
function clickScopeRow(idx) {
  addonRowsOpen.value[idx] = !addonRowsOpen.value[idx];
}

// Resolve a tenant GUID to a friendly display name from availableTenants.
function tenantNameFor(tenantId) {
  if (!tenantId) return "";
  const t = availableTenants.value.find((x) => x.tenantId === tenantId);
  return t ? t.displayName || t.defaultDomain || "" : "";
}

async function checkAzureStatus() {
  try {
    const r = await fetch("/auth/azure/status");
    if (r.ok) {
      const data = await r.json();
      azureConnected.value = data.connected;
      if (data.connected) {
        sessionStorage.removeItem("authTenant");
        azureUserEmail.value = data.user?.email || data.user?.name || "";
        azureSubscriptions.value = data.subscriptions || [];
        azureManagementGroups.value = data.managementGroups || [];
        azureApis.value = data.apis || [];
        graphEnabled.value = data.graphEnabled || false;
        const gt = data.graphTier || "";
        licensesEnabled.value = gt.includes("licenses");
        chargebackEnabled.value = gt.includes("chargeback");
        copilotCostEnabled.value = gt.includes("copilotcost");
        copilotChangesEnabled.value = gt.includes("copilotchanges");
        logAnalyticsEnabled.value = data.logAnalyticsEnabled || false;
        storageEnabled.value = data.storageEnabled || false;
        // Fetch tenant list after connecting
        fetchTenants();
        // First-time onboarding: glow-tour the add-on rows
        runAddonsTour();
      }
    }
  } catch {
    if (consentAttempt && consentAttempt.tier !== "github") tenantError.value = true;
  }
  finishConsent("azure");
}

async function fetchTenants() {
  try {
    const r = await fetch("/auth/azure/tenants");
    if (r.ok) {
      const data = await r.json();
      availableTenants.value = data.tenants || [];
      currentTenantId.value = data.currentTenantId || "";
      // Persist tenants to localStorage so they appear as clickable buttons
      // on future visits — even before connecting
      if (availableTenants.value.length > 0) {
        localStorage.setItem(
          "knownTenants",
          JSON.stringify(availableTenants.value),
        );
      }
    }
  } catch {}
}

// Load previously discovered tenants from localStorage
const savedTenants = computed(() => {
  try {
    return JSON.parse(localStorage.getItem("knownTenants") || "[]");
  } catch {
    return [];
  }
});

function switchTenant(tid) {
  startAuth("azure", "/auth/microsoft", tid);
}

// Content-free: which access the user went to grant and from where (the sidebar or a button in the chat), so the
// effect of the in-chat Connect Azure button on signed-out cost questions can be measured. The tenant is never sent.
function trackConnectClick(url, source, card = null) {
  const target = new URL(url, window.location.origin);
  const tier = target.pathname === "/auth/github"
    ? "github"
    : target.searchParams.get("tier") || "base";
  // No draft, prompt, attachment or approval crosses a sign-in. A saved question must be reloaded by its owner.
  sessionStorage.setItem(consentStorageKey, JSON.stringify({
    tier, source, at: Date.now(),
    ...(tier === "base" ? {} : { card, owner: props.user?.id, session: currentSessionId.value, turn: lastUserIndex.value }),
  }));
  window.__trackAppInsightsEvent?.("chat.connect.click", {
    tier,
    source,
    sessionId: currentSessionId.value || "",
  });
}

function dismissAccess() {
  pricingSetupOpen.value = false;
  accessCard.value = null;
  consentReturn.value = null;
  tenantError.value = false;
  gitHubError.value = false;
}

function finishConsent(provider) {
  if (!consentAttempt || (consentAttempt.tier === "github") !== (provider === "github")) return;
  const { tier, source, card, session, turn, owner } = consentAttempt;
  consentAttempt = null;
  const usable = tier === "all"
    ? ["licenses", "chargeback", "loganalytics", "storage", "copilotcost"].every(consentTierGranted)
    : consentTierGranted(tier);
  const granted = usable && !tenantError.value && !gitHubError.value;
  window.__trackAppInsightsEvent?.("chat.connect.return", { tier, source, usable: String(granted) });
  if (!granted) {
    if (provider === "github") gitHubError.value = true;
    else tenantError.value = true;
  }
  if (tier === "base") {
    if (granted && source === "chat") consentReturn.value = { tier, source };
    return;
  }
  if (!owner || owner !== props.user?.id) return;
  if (source === "starter" && azureConnected.value)
    accessCard.value = navigationPromptGroups.value.flatMap((g) => g.prompts)
      .find((q) => q.requiresCopilotCost && q.label === card) || null;
  if (granted && (source === "chat" || accessCard.value))
    consentReturn.value = { tier, source, session, turn };
}

const resumableQuestion = computed(() => {
  const saved = consentReturn.value;
  if (!saved || currentJob.value || activeChanges.value.some((c) => c.status === "awaitingApproval")) return "";
  if (accessCard.value && copilotCostEnabled.value) return accessCard.value.prompt;
  if (!saved.session || saved.session !== currentSessionId.value || saved.turn !== lastUserIndex.value) return "";
  return messages.value[saved.turn]?.role === "user" ? messages.value[saved.turn].content : "";
});

function reviewAfterConsent() {
  if (!resumableQuestion.value || input.value.trim()) return;
  input.value = resumableQuestion.value;
  const { tier, source } = consentReturn.value;
  reviewedConsent = { tier, source, session: currentSessionId.value, question: input.value };
  window.__trackAppInsightsEvent?.("chat.connect.review", { tier, source });
  dismissAccess();
  nextTick(() => inputEl.value?.focus());
}

function connectAzure() {
  if (authLoading.value) return;
  const requestedTenant = tenantBoxOpen.value ? tenantId.value.trim() : "";
  tenantInvalid.value =
    Boolean(requestedTenant) && !isValidTenantIdentifier(requestedTenant);
  if (tenantInvalid.value) return;
  startAuth("azure", "/auth/microsoft", requestedTenant);
}

// A tenant typed in the signed-out sidebar also applies to the in-chat Connect Azure button.
function consentHref(href) {
  if (azureConnected.value || !tenantBoxOpen.value) return href;
  return consentActionKey(href) === "base"
    ? withTenantIdentifier(href, tenantId.value)
    : href;
}

function followConsentAction(href) {
  trackConnectClick(href, "chat");
  if (consentActionKey(href) === "github") return;
  const tenant = new URL(
    consentHref(href),
    window.location.origin,
  ).searchParams.get("tenant");
  if (tenant) sessionStorage.setItem("authTenant", tenant);
  else sessionStorage.removeItem("authTenant");
}

function startAuth(provider, url, selectedTenant = "") {
  const tenant = normalizeTenantIdentifier(selectedTenant);
  if (selectedTenant.trim() && !tenant) {
    tenantInvalid.value = true;
    tenantBoxOpen.value = true;
    authLoading.value = "";
    sessionStorage.removeItem("authLoading");
    return;
  }
  trackConnectClick(url, "sidebar");
  authLoading.value = provider;
  sessionStorage.setItem("authLoading", provider);
  if (tenant) sessionStorage.setItem("authTenant", tenant);
  else sessionStorage.removeItem("authTenant");
  const authUrl = withTenantIdentifier(url, tenant);
  setTimeout(() => {
    window.location.href = authUrl;
  }, 100);
}

async function checkGitHubStatus() {
  try {
    const r = await fetch("/auth/github/status");
    if (!r.ok) return;
    const data = await r.json();
    gitHubConfigured.value = data.configured === true;
    gitHubConnected.value = data.connected === true;
    gitHubLogin.value = gitHubConnected.value ? data.login || "" : "";
    const reach = [];
    if (gitHubConnected.value && data.organizations?.length)
      reach.push("Organizations: " + data.organizations.join(", "));
    if (gitHubConnected.value && data.enterprises?.length)
      reach.push("Enterprises: " + data.enterprises.join(", "));
    gitHubScopes.value = reach.join("\n");
    if (gitHubConnected.value) gitHubError.value = false;
  } catch {
    if (consentAttempt?.tier === "github") gitHubError.value = true;
  } finally {
    finishConsent("github");
  }
}

function connectGitHub() {
  if (authLoading.value) return;
  trackConnectClick("/auth/github", "sidebar");
  authLoading.value = "github";
  sessionStorage.setItem("authLoading", "github");
  setTimeout(() => {
    window.location.href = "/auth/github";
  }, 100);
}

async function disconnectGitHub() {
  try {
    const r = await fetch("/auth/github/disconnect", { method: "POST" });
    if (!r.ok) return;
    gitHubConnected.value = false;
    gitHubLogin.value = "";
    gitHubScopes.value = "";
  } catch {}
}

async function disconnectAzure() {
  try {
    await fetch("/auth/azure/disconnect", { method: "POST" });
    azureConnected.value = false;
    azureUserEmail.value = "";
    azureSubscriptions.value = [];
    azureManagementGroups.value = [];
    azureApis.value = [];
    graphEnabled.value = false;
    licensesEnabled.value = false;
    chargebackEnabled.value = false;
    logAnalyticsEnabled.value = false;
    storageEnabled.value = false;
    copilotCostEnabled.value = false;
    copilotChangesEnabled.value = false;
    maturityScores.crawl = null;
    maturityScores.walk = null;
    maturityScores.run = null;
    maturityScores.playbook = null;
    // Reset onboarding so a fresh reconnect replays the add-ons tour.
    localStorage.removeItem("addons-tour-shown");
    await clearMessages();
  } catch {}
}

async function revokeAllPermissions() {
  if (
    !confirm(
      "This will disconnect your session and clear all tokens. When you reconnect, you'll see the consent screen again.\n\nTo fully revoke app permissions in Entra ID, visit: https://myapps.microsoft.com\n\nContinue?",
    )
  )
    return;
  try {
    // Server-side revoke removes consent grants from Entra ID
    await fetch("/auth/azure/revoke", { method: "POST" });
    azureConnected.value = false;
    azureUserEmail.value = "";
    azureSubscriptions.value = [];
    azureManagementGroups.value = [];
    azureApis.value = [];
    graphEnabled.value = false;
    licensesEnabled.value = false;
    chargebackEnabled.value = false;
    logAnalyticsEnabled.value = false;
    storageEnabled.value = false;
    copilotCostEnabled.value = false;
    copilotChangesEnabled.value = false;
    // Reset onboarding so the next reconnect replays the add-ons tour.
    localStorage.removeItem("addons-tour-shown");
    await clearMessages();
  } catch {}
}

watch(azureConnected, async (connected, wasConnected) => {
  if (!connected) {
    ++sessionsRefresh;
    dismissAccess();
    reviewedConsent = null;
    sessionConsentActions.clear();
    unlistedSessionIds.clear();
    sessions.value = [];
    currentSessionId.value = null;
    return;
  }
  collapsedSections.crawl = true;
  collapsedSections.walk = true;
  collapsedSections.run = true;
  collapsedSections.playbook = true;
  collapsedSections.playbookRoot = true;
  collapsedSections.pb_crawl = true;
  collapsedSections.pb_walk = true;
  collapsedSections.pb_run = true;
  collapsedSections.pb_playbook = true;
  // Only reset after an ACTUAL OAuth return. On every ordinary page reload the
  // reactive value also hydrates false→true; treating that as a new connection
  // called /api/chat/reset, created an orphan empty session, and replaced the
  // tab's persisted active conversation before restore could run.
  if (!wasConnected && returningBaseSignIn) {
    returningBaseSignIn = false;
    await clearMessages();
  }
  // Hydrate the Conversations sidebar with this user's saved sessions.
  await loadSessions();
});

function dismissPopover() {
  hoveredTool.value = null;
}

async function fetchModels() {
  try {
    const r = await fetch("/api/models");
    if (r.ok) {
      const models = await r.json();
      if (Array.isArray(models) && models.length > 0) {
        const ids = models.map((m) => m.id || m.name || m).filter(Boolean);
        availableModels.value = ids;
        // The backend always chats with its configured deployment and ignores
        // the request's model field — track the advertised id for display only.
        if (ids.length > 0) selectedModel.value = ids[0];
      }
    }
  } catch {}
}

// Pre-warm the conversation as soon as we know the user's identity, so the
// first prompt skips server-side conversation creation on the critical path.
// Fire-and-forget; any failure is harmless — the first /api/chat just creates
// the conversation then.
let warmedUp = false;
function warmUpSession() {
  if (warmedUp) return;
  warmedUp = true;
  fetch("/api/chat/warmup", {
    method: "POST",
    credentials: "same-origin",
  }).catch(() => {
    warmedUp = false; // allow a later retry if the warm-up call itself failed
  });
}

// Handle user login/logout
watch(
  () => props.user,
  (newUser, oldUser) => {
    if (newUser && !oldUser) {
      // User just logged in — fetch models and Azure status
      fetchModels();
      checkAzureStatus();
      checkGitHubStatus();
      warmUpSession();
    } else if (!newUser && oldUser) {
      // User logged out — clear all UI state
      clearMessages();
      warmedUp = false;
      azureConnected.value = false;
      azureUserEmail.value = "";
      azureSubscriptions.value = [];
      azureManagementGroups.value = [];
      azureApis.value = [];
      gitHubConnected.value = false;
      gitHubLogin.value = "";
      gitHubScopes.value = "";
      input.value = "";
      abortClientStreams("discard");
    }
  },
);

onMounted(async () => {
  navigationMedia.addEventListener("change", updateNavigationLayout);
  document.addEventListener("click", dismissPopover);
  document.addEventListener("visibilitychange", onVisibilityChange);
  window.addEventListener("focus", onWindowFocus);
  window.addEventListener("resize", resizeMountedCharts);
  startChartSizePolling();
  // Sticky-scroll wiring: manual scrolls toggle following; ResizeObservers
  // keep the view pinned through ANY height change — content growth
  // (thinking panel, streamed text, charts) via .messages-inner, and
  // viewport shrink (composer autogrow, deck/script cards) via .messages.
  messagesEl.value?.addEventListener("scroll", onMessagesScroll, {
    passive: true,
  });
  if (typeof ResizeObserver !== "undefined" && messagesEl.value) {
    messagesResizeObserver = new ResizeObserver(() => scrollToBottom());
    messagesResizeObserver.observe(messagesEl.value);
    const inner = messagesEl.value.querySelector(".messages-inner");
    if (inner) messagesResizeObserver.observe(inner);
  }
  // Delegated handler for model-marked prompt chips ([label](prompt:...) links
  // rendered by renderContent). Delegation survives v-html re-renders.
  document.addEventListener("click", (e) => {
    const chip = e.target.closest?.(".prompt-chip");
    if (!chip) return;
    const q = chip.getAttribute("data-prompt");
    if (q && !streaming.value && !clearing.value) sendPrompt(q);
  });
  // Dev helper: window.__simulateCool(waitSec?) injects a synthetic ghost
  // "cooling down" row in the current session's tool sidebar so you can
  // verify the throttle UI without forcing a real 429. Uses the same deadline
  // model as a real request. Dev-build only —
  // gated on Vite's import.meta.env.DEV so production bundles don't ship it.
  if (import.meta.env.DEV) {
    window.__simulateCool = (wait = 15, status = 429) => {
      const sid = currentSessionId.value || "__pending__";
      const list = perSessionCoolers.get(sid) || [];
      const cooler = {
        _uid: `c-sim-${Date.now()}`,
        _key: `sim|${Date.now()}`,
        _isCooler: true,
        ...createRequestProgress(
          {
            tool: "azure",
            url: "/synthetic/cost-query",
            attempt: 1,
            waitSeconds: wait,
            status,
            willRetry: true,
          },
          Date.now(),
          "Synthetic cost request",
        ),
        expanded: false,
        done: false,
      };
      cooler._timer = setTimeout(
        () => {
          const arr = perSessionCoolers.get(sid) || [];
          perSessionCoolers.set(
            sid,
            arr.filter((x) => x._uid !== cooler._uid),
          );
        },
        wait * 1000 + 500,
      );
      list.push(cooler);
      perSessionCoolers.set(sid, [...list]);
      // eslint-disable-next-line no-console
      console.log(
        "[simulateCool] injected ghost row for",
        wait,
        "s in session",
        sid,
      );
      return cooler._uid;
    };
  }
  // Restore conversations belonging to this browser's current identity.
  setTimeout(() => {
    loadSessions();
  }, 500);
  // Jobs pane liveness: tick the countdown clock every 30 s, and poll job
  // statuses every 45 s while the tab is visible — so a job that ran in the
  // background flips to "ran Xm ago / next in Y" without any user action.
  jobsTickTimer = setInterval(() => {
    nowTick.value = Date.now();
  }, 30000);
  jobsPollTimer = setInterval(() => {
    if (azureConnected.value && document.visibilityState === "visible")
      loadJobs();
  }, 45000);
  // Restore the last conversation after a full page reload/navigation — the
  // server keeps executing turns while the page is gone, so coming back should
  // always show the conversation (and pick up an answer that finished, or poll
  // for one still running). Works for anonymous users too via sessionStorage;
  // Entra users additionally get currentSessionId from /api/sessions.
  setTimeout(async () => {
    try {
      // The active conversation is tab-scoped. Prefer the id persisted in this
      // tab over the process-global server current id (another tab may have
      // selected a different conversation). Validate it before adopting it.
      let sid = null;
      try {
        sid = sessionStorage.getItem("finops_last_session") || null;
      } catch {}
      sid ||= currentSessionId.value;
      if (!sid) return;
      const r = await fetch(
        `/api/sessions/${encodeURIComponent(sid)}/messages`,
      );
      if (!r.ok) {
        try {
          sessionStorage.removeItem("finops_last_session");
        } catch {}
        return;
      }
      const msgs = (await r.json()).messages || [];
      if (!msgs.length) return;
      currentSessionId.value = sid;
      if (messages.value.length === 0 && !streaming.value) {
        await reloadSessionTranscript(sid);
        window.__trackAppInsightsEvent?.("chat.session.restored", {
          sessionId: sid,
        });
        // Page was reloaded mid-turn: the transcript ends with a user message
        // and no answer yet (the reload severed the SSE but the server kept
        // going). Poll the persisted transcript until the answer lands.
        const restored = messages.value;
        const last = restored[restored.length - 1];
        const lastUser = [...restored].reverse().find((m) => m.role === "user");
        if (
          last &&
          (last.role === "user" || last.role === "system") &&
          lastUser
        ) {
          tryRecoverPersistedAnswer(sid, String(lastUser.content || ""));
        }
      }
    } catch {}
  }, 1200);
  // Restore auth loading state after OAuth redirect (page reload clears ref)
  const pendingAuth = sessionStorage.getItem("authLoading");
  const savedConsent = sessionStorage.getItem(consentStorageKey);
  sessionStorage.removeItem(consentStorageKey);
  if (savedConsent) {
    try {
      const attempt = JSON.parse(savedConsent);
      if (Date.now() - attempt.at < 30 * 60 * 1000 &&
          (attempt.tier === "all" || consentActionKey(consentActionHref(attempt.tier))) &&
          ["chat", "sidebar", "starter"].includes(attempt.source))
        consentAttempt = attempt;
    } catch {
      tenantError.value = true;
    }
  }
  returningBaseSignIn = pendingAuth === "azure" && (!consentAttempt || consentAttempt.tier === "base");
  if (pendingAuth) {
    authLoading.value = pendingAuth;
  }
  const pendingTenant = sessionStorage.getItem("authTenant") || "";
  if (isValidTenantIdentifier(pendingTenant)) {
    tenantId.value = pendingTenant;
    tenantBoxOpen.value = true;
  }
  // Handle Azure OAuth error redirect
  const params = new URLSearchParams(window.location.search);
  const azureError = params.get("azure_error");
  if (azureError) {
    tenantError.value = true;
    tenantBoxOpen.value = true;
    window.history.replaceState({}, "", window.location.pathname);
  }
  if (params.get("github_error")) {
    gitHubError.value = true;
    window.history.replaceState({}, "", window.location.pathname);
  }
  // Handle admin consent success — chain through each tier silently to populate
  // session tokens. Each redirect is silent because admin pre-approved everything.
  const adminConsentOk = params.get("admin_consent");
  if (adminConsentOk === "ok") {
    window.history.replaceState({}, "", window.location.pathname);
    sessionStorage.setItem("authLoading", "azure");
    authLoading.value = "azure";
    // Kick off silent token acquisition for the first add-on tier — the
    // existing tier-based flow handles the rest as the user clicks each.
    // Fastest UX: redirect to licenses tier first; user will see brief loading then refresh
    setTimeout(() => {
      window.location.href = "/auth/microsoft?tier=licenses&postadmin=1";
    }, 400);
    return;
  }
  try {
    const r = await fetch("/api/version");
    if (r.ok) {
      const v = await r.json();
      buildSha.value = v.sha || "";
      buildNumber.value = v.build || "0";
      buildBranch.value = v.branch || "";
    }
  } catch {}
  // Fetch available models and Azure status in parallel
  if (props.user) {
    warmUpSession();
    await Promise.all([fetchModels(), checkAzureStatus(), checkGitHubStatus()]);
  }
  // Clear auth loading overlay now that status is resolved
  if (pendingAuth) {
    sessionStorage.removeItem("authLoading");
    authLoading.value = "";
  }
});

// Background-tab recovery state. Browsers freeze/minimize background tabs, which
// suspends the in-flight SSE fetch. The backend never aborts the turn on client
// disconnect — it keeps generating and persists the answer to disk (see
// ChatEndpoints RequestAborted handler) — so on return we reconcile against the
// server's persisted transcript. We deliberately never abort a healthy stream
// on a client timer: reasoning models are legitimately silent for many seconds
// (time-to-first-token, long tool calls), so any "no bytes for N ms" rule would
// kill good answers.
let hiddenDuringStream = false; // a turn was in flight when we lost foreground
const documentIsHidden = ref(
  typeof document !== "undefined" && document.hidden,
);
let reconcilingSid = null; // session id currently being reconciled (dedupe)

function abortClientStreams(reason = "discard") {
  const seen = new Set();
  for (const state of activeStreams.values()) {
    if (seen.has(state)) continue;
    seen.add(state);
    state.abortReason = reason;
    state.probeVersion++;
    try {
      state.controller.abort();
    } catch {}
  }
}

// Persist the active conversation id across full page reloads (same browser
// session). Entra users can re-find conversations via the sidebar, but for
// anonymous users currentSessionId lives only in JS memory — without this a
// reload orphans a conversation whose turn is still running server-side.
watch(currentSessionId, (id) => {
  answerReady.value = false;
  try {
    if (id) sessionStorage.setItem("finops_last_session", id);
  } catch {}
});

async function clearMessages() {
  // Prevent concurrent send() while resetting
  clearing.value = true;
  // Abort every client reader first. The server intentionally keeps discarded
  // turns running unless the user pressed the explicit Stop control.
  abortClientStreams("discard");
  // Supersede any attached server-turn poller: it would otherwise reload the
  // previous conversation into this fresh view when that turn finishes.
  serverTurnPollToken++;
  serverTurn.value = null;
  clearNotice("working", "reconnecting", "busy");
  messages.value = [];
  streamBuffer.value = "";
  streamFailure.value = null;
  perSessionToolCalls.clear();
  perSessionCharts.clear();
  perSessionArtifacts.clear();
  streamFollowUp.value = null;
  streamBuffer.value = "";
  resetStreamActivity();
  // Reset preserves files bound to the previous conversation. Pending uploads
  // that finish after this point detect their missing uid and delist themselves.
  await clearAttachments(false);
  activeTools.value = [];
  hoveredTool.value = null;
  // Drop any tracked background streams — on logout/reset they belong to
  // a different identity and would otherwise leave stale "live" dots.
  runningSessions.clear();
  input.value = "";
  disposeMountedCharts();
  // Reset FinOps maturity scores in the sidebar
  maturityScores.crawl = null;
  maturityScores.walk = null;
  maturityScores.run = null;
  maturityScores.playbook = null;
  try {
    const r = await fetch("/api/chat/reset", { method: "POST" });
    if (r.ok) {
      try {
        const j = await r.json();
        if (j && j.sessionId) currentSessionId.value = j.sessionId;
      } catch {}
    }
  } catch {}
  await loadSessions();
  clearing.value = false;
}

function requestServerStop(state) {
  if (!state || state.stopRequest || !state.sid || state.sid === "__pending__")
    return;
  state.abortReason = "stop";
  state.stopRequest = fetch("/api/chat/stop", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ sessionId: state.sid }),
    keepalive: true,
  })
    .then(async (r) => (r.ok ? await r.json() : null))
    .catch(() => null);
  state.controller.abort();
}

function stopGeneration() {
  // After a reload or a severed/busy stream this tab has no stream for the
  // turn it is showing; stop that server turn directly. Checked first so the
  // single-stream fallback below can't stop a background conversation instead.
  if (serverTurnStoppable.value) {
    stopServerTurn(serverTurn.value.sessionId);
    return;
  }
  // Aborting only the client fetch leaves the turn running server-side AND the
  // one-turn-per-session gate held, so the next prompts bounce back as "busy" and
  // read as empty answers. Tell the server to abort the turn too. keepalive so it
  // still goes out if the page is being unloaded.
  const sid = currentSessionId.value || "__pending__";
  // Before the first session event a direct miss is normal; with exactly one
  // stream in flight it is unambiguously the one
  // the Stop button is attached to.
  const state =
    activeStreams.get(sid) ??
    (activeStreams.size === 1 ? [...activeStreams.values()][0] : null);
  if (!state) return;
  state.stopRequested = true;
  requestServerStop(state);
}

// Execution sidebar: one group per question, newest first, each summarised by
// call count, failures and kinds of calls. Calls keep their order inside a
// group; a live call with the id of a restored one replaces it in place.
const toolGroups = computed(() => {
  const groups = [];
  const located = new Map();
  let group = null;
  let questions = 0;
  const ensureGroup = () => {
    if (!group) {
      group = { key: "q-start", messageIndex: null, number: 0, question: "", calls: [] };
      groups.push(group);
    }
    return group;
  };
  const add = (tc, prefix) => {
    if (tc.id != null && located.has(tc.id)) {
      const at = located.get(tc.id);
      at.group.calls[at.index] = { ...tc, _uid: `${prefix}-${tc.id}` };
      return;
    }
    const target = ensureGroup();
    if (tc.id != null) located.set(tc.id, { group: target, index: target.calls.length });
    target.calls.push({
      ...tc,
      _uid: tc.id != null ? `${prefix}-${tc.id}` : `${prefix}-${target.key}-${target.calls.length}`,
    });
  };
  messages.value.forEach((msg, index) => {
    if (msg.role === "user") {
      group = { key: `q-${index}`, messageIndex: index, number: ++questions, question: msg.content || "", calls: [] };
      groups.push(group);
    } else {
      for (const tc of msg.toolCalls || []) add(tc, "msg");
    }
  });
  for (const tc of streamToolCalls.value) add(tc, "stream");
  // Cooldown ghosts are ephemeral; keep the original reference so toggling
  // tc.expanded in the template mutates the reactive source.
  for (const cooler of streamCoolers.value) {
    cooler._uid = cooler._uid || `cool-${crypto.randomUUID()}`;
    ensureGroup().calls.push(cooler);
  }
  return groups
    .filter((g) => g.calls.length > 0)
    .map((g) => ({ ...g, summary: summarizeToolGroup(g.calls) }))
    .reverse();
});

function summarizeToolGroup(calls) {
  const real = calls.filter((tc) => !tc._isCooler);
  const counts = new Map();
  for (const tc of real) {
    const kind = toolKind(tc);
    counts.set(kind, (counts.get(kind) || 0) + 1);
  }
  return {
    total: real.length,
    ...summarizeCoverage(real),
    running: real.some((tc) => !tc.done) || real.length < calls.length,
    kinds: [...counts]
      .sort((a, b) => b[1] - a[1])
      .map(([label, count]) => ({ label, count })),
  };
}

// The source a call reached, for a group's summary: Pricing, Web search, Cost Management…
function toolKind(tc) {
  if (tc.tool === "web_search") return "Web search";
  if (tc.tool === "QueryAzure") {
    let args = tc.args;
    if (args && typeof args === "string") {
      try {
        args = JSON.parse(args);
      } catch {
        args = null;
      }
    }
    const urls = String(args?.url || "")
      .split(/\r?\n/)
      .map((line) => line.trim())
      .filter(Boolean);
    if (!urls.length && args?.query) return "Calculation";
    const source = _query_label({ ...args, url: urls[0] || args?.url || "" }).split(" · ")[0];
    return source === "Web" ? "Web page" : source.startsWith("Batch") ? "Batch" : source;
  }
  return toolNameLabel(tc).split(" · ")[0];
}

// The newest question's calls are open; a user's choice for any group sticks
// until they switch conversations.
const toolGroupOpen = reactive(new Map());
watch(currentSessionId, () => {
  toolGroupOpen.clear();
  evidenceOverlay.value = false;
});
function isToolGroupOpen(group) {
  return toolGroupOpen.get(group.key) ?? group.key === toolGroups.value[0]?.key;
}
function toggleToolGroup(group) {
  const open = !isToolGroupOpen(group);
  toolGroupOpen.set(group.key, open);
  if (open && group.messageIndex != null) scrollToMessage(group.messageIndex);
}
function scrollToMessage(index) {
  const row = messagesEl.value?.querySelector(`[data-msg-index="${index}"]`);
  if (!row) return;
  const reduce = window.matchMedia?.("(prefers-reduced-motion: reduce)").matches;
  row.scrollIntoView({
    block: "start",
    behavior: reduce || document.hidden ? "auto" : "smooth",
  });
}

// Live status line under the panel title while the agent works; nothing once
// it is done (the count beside the title already says how many calls ran).
const agentStatus = computed(() => {
  if (!streaming.value) return "";
  // Find the most recent in-flight tool call
  const running = [...allToolCalls.value].reverse().find((t) => !t.done);
  if (running) return friendlyToolLabel(running) + "…";
  return "thinking…";
});

function resetStreamActivity() {
  streamReasoning.value = "";
  reasoningSegment.value = "";
  reasoningOpen.value = true;
  streamWriting.value = false;
}

const runningStreamTools = computed(() =>
  streamToolCalls.value.filter((tc) => !tc.done),
);
const billingProgress = computed(() => {
  const batch = runningStreamTools.value.find((tc) => tc.costProgress)?.costProgress;
  if (!batch) return "";
  return `Billing scopes checked: ${batch.checkedScopes} of ${batch.total}` +
    (batch.unavailable ? ` · ${batch.unavailable} with gaps` : "");
});

// The activity row under the live answer: shown until text arrives, and again
// whenever the model goes back to tools or thinking. A cooldown has its own
// card, so the row steps aside rather than describing the same wait twice.
const showStreamActivity = computed(
  () =>
    streaming.value &&
    !streamFailure.value &&
    !sessionNotice.value?.progress &&
    !noticeActivity.value &&
    (runningStreamTools.value.length > 0 ||
      !streamBuffer.value ||
      !streamWriting.value),
);

function reasoningHeading(text) {
  let heading = "";
  for (const match of String(text || "").matchAll(/\*\*([^*\n]{2,90})\*\*/g))
    heading = match[1].trim();
  return heading;
}

const streamActivityLabel = computed(() => {
  const running = runningStreamTools.value;
  if (running.length) {
    const phrase = activityPhrase(running[running.length - 1]);
    return running.length > 1
      ? `${phrase} and ${running.length - 1} more`
      : phrase;
  }
  return reasoningHeading(reasoningSegment.value) || "Thinking";
});

// Sentence-case counterpart of friendlyToolLabel for the activity row.
const ACTIVITY_SOURCES = {
  ARM: "Azure Resource Manager",
  Azure: "Azure",
  Graph: "Microsoft Graph",
  KQL: "Log Analytics",
};
function activityPhrase(tc) {
  if (tc?.cooling && !tc.done) return progressView(tc.cooling).title;
  let args = tc?.args;
  if (args && typeof args === "string") {
    try {
      args = JSON.parse(args);
    } catch {
      args = null;
    }
  }
  switch (tc?.tool) {
    case "QueryAzure": {
      if (args?.batchRef) return "Recalculating across the original billing scopes";
      const urls = String(args?.url || "")
        .split(/\r?\n/)
        .map((line) => line.trim())
        .filter(Boolean);
      if (!urls.length && args?.query) return "Calculating";
      const label = _query_label({ ...args, url: urls[0] || "" });
      const source = label.split(" · ")[0];
      let phrase;
      if (source === "Pricing")
        phrase = label.includes(" · ")
          ? `Checking retail prices for ${label.split(" · ")[1]}`
          : "Checking retail prices";
      else if (source === "Docs") phrase = "Reading Microsoft Learn";
      else if (source === "Specs") phrase = "Checking the API specification";
      else if (source === "Health") phrase = "Checking Azure status";
      else if (source === "Export" || source === "Exports")
        phrase = "Reading cost exports";
      else if (source === "Web")
        phrase = label.includes(" · ") ? `Reading ${label.split(" · ")[1]}` : "Reading the web";
      else if (source.startsWith("Batch")) phrase = "Running queries";
      else phrase = `Querying ${ACTIVITY_SOURCES[source] || source}`;
      return urls.length > 1 ? `${phrase} (${urls.length} requests)` : phrase;
    }
    case "web_search":
      return "Searching the web";
    case "microsoft_docs_search":
      return "Searching Microsoft Learn";
    case "microsoft_docs_fetch":
      return "Reading Microsoft Learn";
    case "QueryUploadedFile":
      return "Reading your file";
    case "GenerateScript":
      return "Writing the script (can take a minute)";
    case "GenerateHtmlPresentation":
      return "Building the deck (can take a minute or two)";
    case "GenerateMaturityReport":
      return "Building the report";
    case "GenerateDataReport":
      return "Preparing the file (can take a minute or two)";
    case "RenderChart":
    case "RenderAdvancedChart":
      return "Drawing the chart";
    case "ReportMaturityScore":
      return "Scoring";
    case "GetScoreHistory":
      return "Reading score history";
    case "ApplyAzureChange":
      return "Preparing the change for your approval";
    case "RecordSavingsAction":
    case "UpdateSavingsAction":
      return "Updating the savings ledger";
    case "GetSavingsLedger":
      return "Reading the savings ledger";
    case "SuggestFollowUp":
      return "Suggesting next steps";
    case "PublishFAQ":
      return "Publishing the FAQ";
    case "ReportJobOutcome":
      return "Recording the run outcome";
    default:
      return "Working";
  }
}

// Working / reconnecting notices describe a live turn, so they share the
// activity row; one-off notices (busy, errors) stay a quiet pill.
const noticeActivity = computed(() => {
  const notice = sessionNotice.value;
  if (!notice || notice.progress) return null;
  if (!["working", "reconnecting"].includes(notice.kind)) return null;
  return {
    label: stripNoticeIcon(notice.text),
    detail: serverTurnDetail.value,
  };
});
function stripNoticeIcon(text) {
  return String(text || "").replace(/^[\u2300-\u23ff\u2600-\u27bf\ufe0f\s]+/u, "");
}

function formatDuration(ms) {
  if (ms == null) return "";
  if (ms < 1000) return ms + "ms";
  return (ms / 1000).toFixed(1) + "s";
}

// ── Friendly tool labels ──
// Detect which Azure API a generic QueryAzure call is hitting
// based on the URL path, and return a short user-facing label that highlights
// the breadth of APIs the agent uses (Cost Management, Resource Graph, etc.).
const AZURE_API_LABELS = [
  // Order matters: more specific first.
  [/microsoft\.costmanagement.*\/forecast/i, "Forecast API"],
  [/microsoft\.costmanagement.*\/exports/i, "Cost Exports"],
  [/microsoft\.costmanagement.*\/scheduledactions/i, "Scheduled Actions"],
  [/microsoft\.costmanagement.*\/views/i, "Cost Views"],
  [/microsoft\.costmanagement/i, "Cost Management"],
  [/microsoft\.consumption.*\/budgets/i, "Budgets"],
  [/microsoft\.consumption.*\/reservation/i, "Reservations"],
  [/microsoft\.consumption.*\/pricesheet/i, "Pricesheet"],
  [/microsoft\.consumption/i, "Consumption"],
  [/microsoft\.billing/i, "Billing"],
  [/microsoft\.capacity\/reservation/i, "Reservations"],
  [/microsoft\.billingbenefits/i, "Savings Plans"],
  [/microsoft\.advisor/i, "Advisor"],
  [/microsoft\.resourcegraph/i, "Resource Graph"],
  [/providers\/microsoft\.insights\/metrics/i, "Azure Monitor Metrics"],
  [/providers\/microsoft\.insights\/eventtypes/i, "Activity Log"],
  [/microsoft\.insights/i, "Azure Monitor"],
  [/microsoft\.operationalinsights/i, "Log Analytics"],
  [/microsoft\.compute\/virtualmachines/i, "Compute · VMs"],
  [/microsoft\.compute\/disks/i, "Compute · Disks"],
  [/microsoft\.compute/i, "Compute"],
  [/microsoft\.containerservice/i, "AKS"],
  [/microsoft\.app\/containerapps/i, "Container Apps"],
  [/microsoft\.network\/publicipaddresses/i, "Network · Public IPs"],
  [/microsoft\.network\/virtualnetworks/i, "Network · VNets"],
  [/microsoft\.network/i, "Network"],
  [/microsoft\.storage/i, "Storage"],
  [/microsoft\.sql/i, "Azure SQL"],
  [/microsoft\.web/i, "App Service"],
  [/microsoft\.documentdb/i, "Cosmos DB"],
  [/microsoft\.cache\/redis/i, "Redis Cache"],
  [/microsoft\.machinelearningservices/i, "Azure ML"],
  [/microsoft\.cognitiveservices/i, "AI Foundry"],
  [/microsoft\.databricks/i, "Databricks"],
  [/microsoft\.datafactory/i, "Data Factory"],
  [/microsoft\.synapse/i, "Synapse"],
  [/microsoft\.security\/securescores/i, "Defender · Secure Score"],
  [/microsoft\.security/i, "Defender for Cloud"],
  [/microsoft\.authorization\/roleassignments/i, "RBAC"],
  [/microsoft\.authorization\/policy/i, "Policy"],
  [/microsoft\.authorization\/locks/i, "Resource Locks"],
  [/microsoft\.authorization/i, "Authorization"],
  [/microsoft\.policyinsights/i, "Policy Insights"],
  [/microsoft\.management\/managementgroups/i, "Management Groups"],
  [/microsoft\.resourcehealth/i, "Resource Health"],
  [/microsoft\.quota/i, "Quota"],
  [/microsoft\.carbon/i, "Carbon"],
  [/microsoft\.migrate/i, "Migrate"],
  [/microsoft\.support/i, "Support"],
  [/\/subscriptions(\?|\/?$)/i, "Subscriptions"],
  [/\/tenants/i, "Tenants"],
  [/\/resources(\?|\/?$)/i, "Resource Manager"],
  [/\/providers/i, "Providers"],
  [/\/resourcegroups/i, "Resource Groups"],
];

function _arm_label(path) {
  if (!path) return null;
  for (const [re, label] of AZURE_API_LABELS) {
    if (!re.test(path)) continue;
    // Several distinct REST operations can share the same friendly label
    // (e.g. /query, /dimensions, /alerts all map to "Cost Management").
    // Append the last action/segment so parallel calls don't look like duplicates.
    const tail = (path.split("?")[0].match(/\/([A-Za-z0-9_-]+)\/?$/) || [])[1];
    if (tail && !new RegExp(tail, "i").test(label)) {
      const t = tail.toLowerCase();
      // Skip noisy id-like tails (guids, version segments).
      if (!/^[0-9a-f]{8,}$/i.test(tail) && !/^\d{4}-\d{2}-\d{2}/.test(tail))
        return `${label} · ${t}`;
    }
    return label;
  }
  return "ARM";
}

function _graph_label(path) {
  if (!path) return null;
  if (/subscribedSkus/i.test(path)) return "Graph · Licenses";
  if (/getMicrosoft365Copilot/i.test(path)) return "Graph · M365 Copilot";
  if (/getM365App/i.test(path)) return "Graph · M365 Apps";
  if (
    /getOffice365|getMailbox|getTeams|getOneDrive|getSharePoint|getEmail/i.test(
      path,
    )
  )
    return "Graph · M365 Reports";
  if (/managedDevices|deviceCompliance/i.test(path)) return "Graph · Intune";
  if (/secureScore/i.test(path)) return "Graph · Secure Score";
  if (/\/users/i.test(path)) return "Graph · Users";
  if (/\/groups/i.test(path)) return "Graph · Groups";
  if (/\/organization/i.test(path)) return "Graph · Org";
  if (/directoryRoles|roleManagement/i.test(path)) return "Graph · Roles";
  return "Microsoft Graph";
}

// QueryAzure reaches every API; label it by the request's host and path.
function _query_label(args) {
  let batch = args?.requests;
  if (typeof batch === "string" && batch.trim()) {
    try {
      batch = JSON.parse(batch);
    } catch {
      batch = null;
    }
  }
  if (batch && !Array.isArray(batch) && Array.isArray(batch.requests))
    batch = batch.requests;
  if (batch) return Array.isArray(batch) && batch.length ? `Batch ×${batch.length}` : "Batch";
  const url = String(args?.url || args?.path || "");
  if (!url) return "Azure";
  if (url.startsWith("/")) return _arm_label(url) || "Azure";
  let parsed;
  try {
    parsed = new URL(url);
  } catch {
    return "Web";
  }
  const host = parsed.hostname.toLowerCase();
  const path = parsed.pathname + parsed.search;
  if (host === "management.azure.com") return _arm_label(path) || "Azure";
  if (host === "graph.microsoft.com") return _graph_label(path) || "Graph";
  if (
    host === "api.loganalytics.io" ||
    host === "api.loganalytics.azure.com" ||
    host === "api.applicationinsights.io"
  )
    return "KQL";
  if (host.endsWith(".blob.core.windows.net"))
    return /[?&]comp=list/i.test(parsed.search) ? "Exports" : "Export";
  if (host === "prices.azure.com") {
    const filter = parsed.searchParams.get("$filter") || "";
    const sku = (filter.match(/(?:armSkuName|serviceName)\s+eq\s+'([^']+)'/i) || [])[1];
    return sku ? `Pricing · ${sku}` : "Pricing";
  }
  if (host === "azure.status.microsoft") return "Health";
  if (host === "learn.microsoft.com") return "Docs";
  if (host === "api.github.com" || host === "raw.githubusercontent.com") return "Specs";
  return `Web · ${host.replace(/^www\./, "")}`;
}

function friendlyToolLabel(tc) {
  if (!tc) return "";
  // Live 429 backoff — set by cooling_down SSE event mid-flight.
  if (tc.cooling && !tc.done) {
    return progressView(tc.cooling).title;
  }
  if (tc.done && tc.coverage?.state && !["complete", "failed"].includes(tc.coverage.state))
    return `${coverageLabel(tc.coverage)} · ${toolKind(tc)}`;
  const httpStatus = toolHttpStatus(tc.result);
  if (tc.done && httpStatus >= 400)
    return `Request failed (HTTP ${httpStatus})`;
  return toolNameLabel(tc);
}

function toolNameLabel(tc) {
  const tool = tc.tool;
  let args = tc.args;
  if (args && typeof args === "string") {
    try {
      args = JSON.parse(args);
    } catch {
      args = null;
    }
  }
  if (tool === "QueryAzure") return args?.batchRef ? "Cost · Recalculate" : _query_label(args);
  if (tool === "web_search") {
    const query = Array.isArray(args?.queries) ? args.queries[0] : "";
    return query ? `Web search · ${query}` : "Web search";
  }
  // Microsoft Learn's MCP tools: a search query, or the page read.
  if (tool === "microsoft_docs_search")
    return args?.query ? `Microsoft Learn · ${args.query}` : "Microsoft Learn";
  if (tool === "microsoft_docs_fetch") {
    const page = String(args?.url || "")
      .replace(/[?#].*$/, "")
      .split("/")
      .filter(Boolean)
      .pop();
    return page ? `Microsoft Learn · ${page}` : "Microsoft Learn";
  }
  if (tool === "GenerateHtmlPresentation") {
    let n = 0;
    try {
      const slides = args?.slidesJson ? JSON.parse(args.slidesJson) : null;
      n = Array.isArray(slides) ? slides.length : 0;
    } catch {}
    return n ? `Deck ×${n}` : "Deck";
  }
  if (tool === "GenerateScript") {
    const lang = (args?.language || args?.lang || "").toLowerCase();
    if (lang.includes("powershell") || lang.includes("ps")) return "PowerShell";
    if (lang.includes("bash") || lang.includes("sh")) return "Bash";
    return "Script";
  }
  if (tool === "RenderChart" || tool === "RenderAdvancedChart") {
    const t = (args?.type || args?.chartType || "").toLowerCase();
    if (t.includes("bar")) return "Chart · bar";
    if (t.includes("pie") || t.includes("doughnut")) return "Chart · pie";
    if (t.includes("line")) return "Chart · line";
    if (t.includes("map")) return "Chart · map";
    return "Chart";
  }
  if (tool === "ReportMaturityScore") {
    const lvl = (args?.level || "").toLowerCase();
    return lvl ? `Score · ${lvl}` : "Score";
  }
  if (tool === "GetScoreHistory") return "History";
  if (tool === "SaveReportSchedule") return "Schedule +";
  if (tool === "ListReportSchedules") return "Schedules";
  if (tool === "DeleteReportSchedule") return "Schedule −";
  if (tool === "PublishFAQ") return "FAQ";
  if (tool === "SuggestFollowUp") return "Follow-up";
  if (tool === "QueryUploadedFile") {
    const mode = (args?.mode || "").toLowerCase();
    return mode ? `File · ${mode}` : "File";
  }
  if (tool === "report_intent") return "Intent";
  return tool;
}

// ── Prompt categories ──
// The start page offers the Crawl / Walk / Run scores (signed in) and each
// section's five questions; signed in, the navigation lists every prompt.
const SCORE_KEYS = ["crawl", "walk", "run"];
function requestedScoreLevel(question) {
  return /(?:^|[.?!]\s+)score my (crawl|walk|run|playbook)(?:-level)? (?:finops )?maturity\b/i
    .exec((question || "").trim())?.[1].toLowerCase();
}
function assessmentGaps(calls) {
  const gaps = new Set((calls || []).filter((tc) => tc.done &&
    ["failed", "partial", "access_required", "throttled"].includes(tc.coverage?.state))
    .map((tc) => coverageLabel(tc.coverage)));
  return gaps.size ? `Evidence to review: ${[...gaps].join(" · ")}.` : "";
}

const scoreCategories = computed(() =>
  SCORE_KEYS.map((key) => {
    const cat = maturityCategories.find((c) => c.key === key);
    if (!cat) return null;
    const scorePrompt =
      (cat.prompts.find((p) => p.label.startsWith("Score ")) || {}).prompt ||
      "";
    return {
      key: cat.key,
      label: cat.label,
      subtitle: cat.subtitle,
      scorePrompt,
    };
  }).filter(Boolean),
);

// Signed in, the start page and the Prompts library open with every product's
// spend side by side, a section of its own beside the other three.
const pricingNavigationSections = computed(() => [
  ...(azureConnected.value ? [allCostsSection] : []),
  ...pricingSections.map((section) => {
    const connected = azureConnected.value && section.connectedPrompts?.length > 0;
    return {
      ...section,
      label: connected && section.connectedLabel ? section.connectedLabel : section.label,
      prompts: connected
        ? [...section.connectedPrompts, ...section.prompts]
        : section.prompts,
    };
  }),
]);

// The start page shows each section's five most important questions; phones
// show the first three (CSS), and More shows the rest in place there.
const START_PAGE_QUESTIONS = 5;
const START_PAGE_PHONE_QUESTIONS = 3;
// The products the agent's answers cover, listed under the start page's title,
// each beside its official icon (public/product-icons, used under each owner's
// terms: see its README) and full name. The cards carry no icons: on every card
// they repeated this list in marks too small to tell apart.
const HERO_PRODUCTS = [
  { key: "azure", icon: "/product-icons/azure.svg", name: "Azure" },
  { key: "foundry", icon: "/product-icons/foundry.svg", name: "Microsoft Foundry" },
  { key: "copilot", icon: "/product-icons/copilot.svg", name: "Microsoft 365 Copilot" },
  { key: "agent365", icon: "/product-icons/agent-365.svg", name: "Microsoft Agent 365" },
  { key: "github", icon: "/product-icons/github.svg", name: "GitHub" },
];
const expandedStarterSections = ref({});

function toggleStarterSection(key) {
  expandedStarterSections.value = {
    ...expandedStarterSections.value,
    [key]: !expandedStarterSections.value[key],
  };
}

// The start page reappears collapsed.
watch(
  () => messages.value.length === 0,
  (empty) => {
    if (empty) expandedStarterSections.value = {};
  },
);

// A badge such as Preview shows once, beside its section's heading, so it must
// hold for every question there: a section whose first question carries one
// shows only the questions that lead it with that badge (the Prompts library
// lists the rest).
const startPageSections = computed(() =>
  pricingNavigationSections.value.map((section) => {
    const expanded = !!expandedStarterSections.value[section.key];
    const badge = section.prompts[0]?.badge ?? "";
    const unbadged = badge
      ? section.prompts.findIndex((prompt) => prompt.badge !== badge)
      : -1;
    const prompts = (
      unbadged === -1 ? section.prompts : section.prompts.slice(0, unbadged)
    ).slice(0, START_PAGE_QUESTIONS);
    return {
      key: section.key,
      label: section.label,
      badge,
      prompts,
      expanded,
      expandable: prompts.length > START_PAGE_PHONE_QUESTIONS,
    };
  }),
);

// Signed in, the navigation lists every prompt group (the maturity levels,
// then the start page's sections in full), each collapsed to one row.
const navigationPromptGroups = computed(() =>
  azureConnected.value
    ? [
        ...maturityCategories.map((cat) => ({
          key: cat.key,
          label: cat.label,
          subtitle: cat.subtitle || "",
          prompts: cat.prompts,
        })),
        ...pricingNavigationSections.value.map((section) => ({
          key: section.key,
          label: section.label,
          subtitle: "",
          prompts: section.prompts,
        })),
      ]
    : [],
);
const openPromptGroups = reactive({});
function togglePromptGroup(key) {
  openPromptGroups[key] = !openPromptGroups[key];
}

// "Make a deck" and "Write a script" follow the latest finished answer.
const lastAnswerIndex = computed(() => {
  const list = messages.value;
  const last = list.length - 1;
  return last >= 0 && list[last].role === "assistant" ? last : -1;
});

// Edit puts the latest question back in the message box once its turn has
// an answer (a failed turn offers the same from its notice).
const lastUserIndex = computed(() =>
  messages.value.findLastIndex((m) => m.role === "user"),
);
const questionEditable = computed(
  () =>
    !currentJob.value &&
    !streaming.value &&
    lastUserIndex.value >= 0 &&
    lastAnswerIndex.value > lastUserIndex.value &&
    !messages.value[lastAnswerIndex.value].failure,
);

// Copy: the answer's text as written (Markdown), with a short confirmation.
const copiedAnswer = ref(-1);
let copiedAnswerTimer = 0;
function answerCopyable(msg) {
  return (
    msg.role === "assistant" &&
    !msg.failure &&
    String(msg.content || "").trim().length > 0
  );
}
async function copyAnswer(msg, index) {
  const text = String(msg.content || "").trim();
  if (!text) return;
  try {
    await navigator.clipboard.writeText(text);
  } catch {
    const area = document.createElement("textarea");
    area.value = text;
    area.setAttribute("readonly", "");
    area.style.position = "fixed";
    area.style.opacity = "0";
    document.body.appendChild(area);
    area.select();
    try {
      document.execCommand("copy");
    } finally {
      area.remove();
    }
  }
  copiedAnswer.value = index;
  clearTimeout(copiedAnswerTimer);
  copiedAnswerTimer = setTimeout(() => (copiedAnswer.value = -1), 2000);
}

// Thumbs up or down on an answer, saved with the conversation; pressing the
// same one again clears it. The answer is identified by the question it
// answers (its 1-based turn), which the replayed transcript counts the same way.
const ANSWER_RATINGS = [
  { rating: "up", label: "Good answer", icon: "thumbUp" },
  { rating: "down", label: "Poor answer", icon: "thumbDown" },
];
const feedbackAvailable = computed(
  () => !currentJob.value && !!currentSessionId.value,
);
function answerTurn(index) {
  return messages.value.slice(0, index).filter((m) => m.role === "user")
    .length;
}
async function rateAnswer(msg, index, rating) {
  const sessionId = currentSessionId.value;
  if (!sessionId || msg.feedbackSaving) return;
  const previous = msg.feedback || null;
  const next = previous === rating ? null : rating;
  msg.feedback = next;
  msg.feedbackSaving = true;
  try {
    const res = await fetch(
      `/api/sessions/${encodeURIComponent(sessionId)}/feedback`,
      {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ turn: answerTurn(index), rating: next || "none" }),
      },
    );
    if (!res.ok) msg.feedback = previous;
  } catch {
    msg.feedback = previous;
  } finally {
    msg.feedbackSaving = false;
  }
}

// The feedback form: general from the top bar and the message box, or about
// one answer, carrying the question it answers and the user's rating.
const feedbackOpen = ref(false);
const feedbackContext = ref(null);
function openFeedback(context = null) {
  feedbackContext.value = context;
  feedbackOpen.value = true;
}
function openAnswerFeedback(msg, index) {
  const question = messages.value
    .slice(0, index)
    .findLast((m) => m.role === "user");
  openFeedback({
    turn: answerTurn(index),
    question: String(question?.content || "").trim(),
    rating: msg.feedback || null,
  });
}
const answerActionsAvailable = computed(
  () =>
    !currentJob.value &&
    !streaming.value &&
    lastAnswerIndex.value >= 0 &&
    messages.value.some((m) => m.role === "user") &&
    !messages.value[lastAnswerIndex.value].failure &&
    String(messages.value[lastAnswerIndex.value].content || "").trim().length >
      0,
);

// ── Maturity scores (set by LLM via ReportMaturityScore tool → SSE) ──
const maturityScores = reactive({
  crawl: null, // null = not scored, array of {id, label, score, detail} when scored
  walk: null,
  run: null,
  playbook: null,
});

function maturityOverall(level) {
  const scores = (maturityScores[level] || []).filter(
    (score) =>
      Number.isFinite(score.score) &&
      (!score.status || score.status === "observed"),
  );
  if (!scores || scores.length === 0) return -1;
  return Math.round(
    scores.reduce((sum, s) => sum + s.score, 0) / scores.length,
  );
}

function maturityNumeric(level) {
  const all = maturityScores[level] || [];
  const scores = all.filter(
    (score) =>
      Number.isFinite(score.score) &&
      (!score.status || score.status === "observed"),
  );
  if (scores.length === 0) return "N/A";
  const avg = scores.reduce((sum, s) => sum + s.score, 0) / scores.length;
  return `${avg.toFixed(1)} (${scores.length}/${all.length})`;
}

function starsText(score) {
  const full = Number.isFinite(score) ? Math.max(0, Math.min(5, Math.round(score))) : 0;
  return `${full}/5`;
}

function maturityStarIcons(score) {
  const full = Number.isFinite(score) ? Math.max(0, Math.min(5, Math.round(score))) : 0;
  return Array.from({ length: 5 }, (_, index) =>
    index < full ? "star" : "starOutline",
  );
}

function starColor(score) {
  if (score >= 4) return "#107c10";
  if (score >= 3) return "#ff8c00";
  if (score >= 1) return "#d83b01";
  return "#a19f9d";
}

function trackFileAction(action) {
  window.__trackAppInsightsEvent?.("chat.file.action", {
    sessionId: currentSessionId.value || "",
    action,
  });
}

function buildStaticDeckPreview(html) {
  const doc = new DOMParser().parseFromString(html, "text/html");
  doc
    .querySelectorAll(
      "script, link[rel='stylesheet'], base, object, embed, form, input#filter, label[for='filter']",
    )
    .forEach((node) => node.remove());
  doc.querySelectorAll("*").forEach((node) => {
    for (const attr of [...node.attributes]) {
      if (attr.name.toLowerCase().startsWith("on"))
        node.removeAttribute(attr.name);
    }
  });
  doc
    .querySelectorAll("img[src^='http:'], img[src^='https:']")
    .forEach((node) => node.remove());
  const style = doc.createElement("style");
  style.textContent = `
    html, body { overflow: auto !important; }
    .deck { height: auto !important; display: block !important; }
    .slide, .slide.active, .slide.prev {
      position: relative !important; inset: auto !important;
      min-height: 100vh !important; opacity: 1 !important;
      visibility: visible !important; transform: none !important;
      transition: none !important; border-bottom: 1px solid #3b3a39;
    }
    .progress, .click-zone, .nav-arrow, .fs-toggle, .dots, .counter, .hint,
    .notes-panel { display: none !important; }
  `;
  doc.head.appendChild(style);
  return `<!doctype html>${doc.documentElement.outerHTML}`;
}

async function openDeckPreview(deck) {
  if (!deck?.fileId) return;
  const request = ++deckPreviewRequest;
  deckPreview.value = deck;
  deckPreviewHtml.value = "";
  deckPreviewError.value = "";
  deckPreviewLoading.value = true;
  await nextTick();
  deckPreviewOverlayEl.value?.focus();
  try {
    const previewUrl = `/api/download/html/${encodeURIComponent(deck.fileId)}?inline=true`;
    const response = await fetch(previewUrl);
    if (!response.ok) {
      throw new Error(
        response.status === 404
          ? "This document has expired. Ask the agent to regenerate it."
          : `Preview failed (${response.status}).`,
      );
    }
    const html = await response.text();
    if (request !== deckPreviewRequest) return;
    deckPreviewHtml.value = buildStaticDeckPreview(html);
    trackFileAction("preview");
  } catch (error) {
    if (request !== deckPreviewRequest) return;
    deckPreviewError.value =
      error?.message || "The document preview could not be loaded.";
  } finally {
    if (request === deckPreviewRequest) deckPreviewLoading.value = false;
  }
}

function closeDeckPreview() {
  deckPreviewRequest++;
  deckPreview.value = null;
  deckPreviewHtml.value = "";
  deckPreviewLoading.value = false;
  deckPreviewError.value = "";
}

// Sidebar categories (FinOps maturity Crawl/Walk/Run/Playbook + Pricing) — see data/sidebarCategories.js

function needsCopilotAccess(question) {
  return question?.requiresCopilotCost && !copilotCostEnabled.value;
}

async function choosePrompt(question) {
  if (question.setup) {
    if (streaming.value || clearing.value || !props.user) return;
    if (currentJob.value && !(await newSession())) return;
    dismissAccess();
    mobileSidebarOpen.value = false;
    pricingSetupOpen.value = true;
    await nextTick();
    inputEl.value?.focus();
    return;
  }
  if (!needsCopilotAccess(question)) return sendQuestion(question.prompt);
  dismissAccess();
  mobileSidebarOpen.value = false;
  accessCard.value = question;
  nextTick(() => document.querySelector(".access-actions a")?.focus({ preventScroll: true }));
}

async function useSetupExample() {
  if (input.value.trim()) return;
  input.value = setupExample;
  await nextTick();
  autoGrowInput();
  inputEl.value?.focus();
}

async function sendQuestion(q) {
  if (streaming.value || clearing.value || !props.user) return;
  mobileSidebarOpen.value = false;
  // A job's conversation is a server-owned run log — sidebar prompts and
  // follow-up buttons are CHAT questions, so hop to a fresh conversation
  // first instead of injecting the question into the job's history (which
  // would also silently steer its future runs).
  if (currentJob.value && !(await newSession())) return;
  input.value = q;
  send();
}

// ── ECharts rendering ──

// The model writes common country names; the loaded world map decides how each
// is spelled, so names resolve against it once it is registered.
function resolveMapSeriesNames(opts) {
  if (!opts || !opts.series) return;
  const known = mapFeatureNames(echarts.getMap?.("world")?.geoJson);
  const series = Array.isArray(opts.series) ? opts.series : [opts.series];
  for (const s of series) {
    if (s.type === "map" && Array.isArray(s.data)) {
      s.data = s.data.map((d) => ({
        ...d,
        name: resolveCountryName(d.name, known),
      }));
    }
  }
}

// World map GeoJSON cache
let worldMapLoaded = false;
let worldMapLoading = null;

function replaceWithChartFallback(option, message) {
  for (const key of Object.keys(option)) {
    delete option[key];
  }

  Object.assign(option, {
    backgroundColor: "transparent",
    title: {
      text: "Chart unavailable",
      subtext: message,
      left: "center",
      top: "middle",
      textStyle: {
        color: CHART_INK,
        fontSize: CHART_FONT_LABEL,
        fontWeight: CHART_WEIGHT_SEMIBOLD,
      },
      subtextStyle: {
        color: CHART_INK_MUTED,
        fontSize: CHART_FONT_CAPTION,
        width: 320,
        overflow: "break",
      },
    },
  });
}

async function ensureWorldMap() {
  if (worldMapLoaded) return;
  if (worldMapLoading) return worldMapLoading;
  worldMapLoading = fetch(
    "https://cdn.jsdelivr.net/npm/echarts@4.9.0/map/json/world.json",
  )
    .then((r) => {
      if (!r.ok) throw new Error(`World GeoJSON returned HTTP ${r.status}`);
      return r.json();
    })
    .then((geoJson) => {
      echarts.registerMap("world", geoJson);
      worldMapLoaded = true;
    })
    .catch(() => {
      // Fallback: convert world-atlas TopoJSON if the canonical map is blocked.
      return fetch(
        "https://cdn.jsdelivr.net/npm/world-atlas@2/countries-110m.json",
      )
        .then((r) => {
          if (!r.ok) throw new Error(`World atlas returned HTTP ${r.status}`);
          return r.json();
        })
        .then((topoData) => {
          const countries = topojsonFeature(
            topoData,
            topoData.objects.countries,
          );
          echarts.registerMap("world", countries);
          worldMapLoaded = true;
        });
    });
  return worldMapLoading;
}

// Minimal TopoJSON feature extraction (avoids importing topojson-client)
function topojsonFeature(topology, obj) {
  const arcs = topology.arcs;
  function decodeArc(arcIdx) {
    const arc = arcs[arcIdx < 0 ? ~arcIdx : arcIdx];
    const coords = [];
    let x = 0,
      y = 0;
    for (const [dx, dy] of arc) {
      x += dx;
      y += dy;
      coords.push([
        x * topology.transform.scale[0] + topology.transform.translate[0],
        y * topology.transform.scale[1] + topology.transform.translate[1],
      ]);
    }
    if (arcIdx < 0) coords.reverse();
    return coords;
  }
  function decodeRing(ring) {
    return ring.reduce((coords, arcIdx) => {
      const decoded = decodeArc(arcIdx);
      return coords.concat(decoded);
    }, []);
  }
  function decodeGeometry(geom) {
    if (geom.type === "Polygon") {
      return {
        type: "Polygon",
        coordinates: geom.arcs.map(decodeRing),
      };
    } else if (geom.type === "MultiPolygon") {
      return {
        type: "MultiPolygon",
        coordinates: geom.arcs.map((polygon) => polygon.map(decodeRing)),
      };
    }
    return geom;
  }
  const features = obj.geometries.map((geom) => ({
    type: "Feature",
    properties: geom.properties || {},
    geometry: decodeGeometry(geom),
  }));
  return { type: "FeatureCollection", features };
}

function buildEChartsOption(raw) {
  let parsed;
  try {
    parsed = typeof raw === "string" ? JSON.parse(raw) : raw;
  } catch {
    return null;
  }

  // Raw ECharts options mode (from RenderAdvancedChart)
  if (parsed.raw === true && parsed.options) {
    try {
      const opts =
        typeof parsed.options === "string"
          ? JSON.parse(parsed.options)
          : parsed.options;
      sanitizeAdvancedChartOptions(opts);
      // Force white/light map styling to match page background
      applyMapDefaults(opts);
      // Mark as needing map registration
      opts._needsMap = needsMapRegistration(opts);
      return opts;
    } catch {
      return null;
    }
  }

  let dataArr;
  try {
    dataArr =
      typeof parsed.data === "string" ? JSON.parse(parsed.data) : parsed.data;
  } catch {
    return null;
  }

  let chartType = (parsed.type || "bar").toLowerCase();
  // Translate `horizontal_bar` to a regular bar with swapped axes — ECharts
  // has no native `horizontal_bar` series type, so without this we'd render
  // an empty chart (axes only, no bars). The LLM frequently emits this value.
  const isHorizontal = chartType === "horizontal_bar";
  if (isHorizontal) chartType = "bar";
  const title = parsed.title || "";
  const seriesName = parsed.seriesName || "";
  const xAxisName = parsed.xAxisName || "";
  const yAxisName = parsed.yAxisName || "";

  // Official Azure brand colors for data visualization
  const colors = [
    "#0078D4", // Azure Blue (primary)
    "#50E6FF", // Azure Cyan
    "#008575", // Azure Teal
    "#D83B01", // Azure Orange
    "#8661C5", // Azure Purple
    "#0063B1", // Azure Dark Blue
    "#00B7C3", // Azure Light Teal
    "#E3008C", // Azure Magenta
    "#FFB900", // Azure Yellow
    "#107C10", // Azure Green
    "#B4009E", // Azure Purple (alt)
    "#002050", // Azure Navy
    "#4F6BED", // Azure Indigo
    "#C239B3", // Azure Orchid
    "#767676", // Azure Gray
  ];

  if (chartType === "pie" || chartType === "funnel") {
    const pieData = dataArr.map((d) =>
      Array.isArray(d) ? { name: String(d[0]), value: d[1] } : d,
    );
    const total = pieData.reduce((sum, d) => sum + (Number(d.value) || 0), 0);

    // Weather-example technique: solid pie (radius 65%), selectedMode 'single'
    // so a slice pops out when clicked, hover shadow emphasis, and a bottom
    // legend listing the categories. Subtitle shows the total.
    return {
      title: {
        text: title,
        subtext:
          chartType === "pie" ? `Total ${total.toLocaleString()}` : undefined,
        left: "center",
        top: 0,
        textStyle: { fontSize: CHART_FONT_LABEL, color: CHART_INK },
        subtextStyle: { fontSize: CHART_FONT_CAPTION, color: CHART_INK_MUTED },
      },
      tooltip: {
        trigger: "item",
        formatter: "{a}\n{b} : {c} ({d}%)",
      },
      legend: {
        bottom: 10,
        left: "center",
        type: "scroll",
        data: pieData.map((d) => d.name),
        textStyle: { color: CHART_INK_MUTED, fontSize: CHART_FONT_CAPTION },
      },
      color: colors,
      series: [
        {
          name: seriesName,
          type: chartType,
          radius: chartType === "pie" ? "65%" : undefined,
          center: ["50%", "52%"],
          selectedMode: chartType === "pie" ? "single" : undefined,
          data: pieData,
          label: {
            show: true,
            formatter: "{b}",
            color: CHART_INK,
            fontSize: CHART_FONT_CAPTION,
          },
          labelLine: { show: true, length: 8, length2: 12 },
          emphasis: {
            itemStyle: {
              shadowBlur: 10,
              shadowOffsetX: 0,
              shadowColor: "rgba(0, 0, 0, 0.5)",
            },
          },
        },
      ],
    };
  }

  // bar, line, scatter
  const categories = dataArr.map((d) =>
    Array.isArray(d) ? String(d[0]) : d.name,
  );

  // X-axis label formatter: wrap long category names onto 2 lines so they're
  // readable without going horizontal. Splits on spaces, dashes, dots, slashes.
  // Falls back to a hard mid-string break if there is no separator.
  const wrapXLabel = (raw) => {
    const s = String(raw ?? "");
    if (s.length <= 14) return s;
    // Find the best mid-ish split character
    const seps = [/\s+/, /-/, /\./, /\//];
    for (const re of seps) {
      const parts = s.split(re);
      if (parts.length >= 2) {
        // Greedy 2-line wrap aiming for balance
        const half = Math.ceil(parts.length / 2);
        const a = parts.slice(0, half).join(" ");
        const b = parts.slice(half).join(" ");
        return `${a}\n${b}`;
      }
    }
    // Hard split
    const mid = Math.ceil(s.length / 2);
    return `${s.slice(0, mid)}\n${s.slice(mid)}`;
  };
  // Decide rotation: only rotate if the longest single label is huge AND many
  // categories — otherwise prefer the 2-line wrap which stays horizontal.
  const longest = categories.reduce((m, c) => Math.max(m, String(c).length), 0);
  const xRotate = categories.length > 14 && longest > 18 ? 30 : 0;
  const xAxisLabel = {
    fontSize: CHART_FONT_CAPTION,
    color: CHART_INK,
    fontWeight: CHART_WEIGHT_MEDIUM,
    interval: 0,
    rotate: xRotate,
    lineHeight: CHART_LINE_CAPTION,
    formatter: wrapXLabel,
  };
  const yAxisLabel = { fontSize: CHART_FONT_CAPTION, color: CHART_INK, fontWeight: CHART_WEIGHT_MEDIUM };

  // Detect multi-series: objects with keys beyond "name" and "value"
  const firstItem = dataArr[0];
  const isMultiSeries =
    firstItem &&
    !Array.isArray(firstItem) &&
    !("value" in firstItem) &&
    Object.keys(firstItem).filter((k) => k !== "name").length > 1;

  // Race line chart: multi-series line with end labels and animation
  if (chartType === "race" && isMultiSeries) {
    const seriesKeys = Object.keys(firstItem).filter((k) => k !== "name");
    return {
      animationDuration: 5000,
      title: {
        text: title,
        left: "center",
        textStyle: { fontSize: CHART_FONT_LABEL, color: CHART_INK },
      },
      tooltip: { trigger: "axis", order: "valueDesc" },
      legend: {
        data: seriesKeys,
        bottom: 0,
        type: "scroll",
        textStyle: { color: CHART_INK_MUTED, fontSize: CHART_FONT_CAPTION },
      },
      color: colors,
      grid: { left: 60, right: 140, bottom: 40, top: 50 },
      xAxis: {
        type: "category",
        data: categories,
        name: xAxisName,
        nameLocation: "center",
        nameGap: 30,
        axisLabel: xAxisLabel,
      },
      yAxis: {
        type: "value",
        name: yAxisName,
        nameLocation: "center",
        nameGap: 45,
        axisLabel: yAxisLabel,
      },
      series: seriesKeys.map((key) => ({
        name: key,
        type: "line",
        showSymbol: false,
        data: dataArr.map((d) => d[key]),
        endLabel: {
          show: true,
          formatter: (params) => `${params.seriesName}: ${params.value}`,
          fontSize: CHART_FONT_CAPTION,
        },
        labelLayout: { moveOverlap: "shiftY" },
        emphasis: { focus: "series" },
      })),
    };
  }

  if (isMultiSeries) {
    const seriesKeys = Object.keys(firstItem).filter((k) => k !== "name");
    return {
      title: {
        text: title,
        left: "center",
        textStyle: { fontSize: CHART_FONT_LABEL, color: CHART_INK },
      },
      tooltip: { trigger: "axis" },
      legend: {
        data: seriesKeys,
        bottom: 0,
        textStyle: { color: CHART_INK_MUTED, fontSize: CHART_FONT_CAPTION },
      },
      color: colors,
      grid: { left: 60, right: 20, bottom: 40, top: 50 },
      xAxis: {
        type: "category",
        data: categories,
        name: xAxisName,
        nameLocation: "center",
        nameGap: 30,
        axisLabel: xAxisLabel,
      },
      yAxis: {
        type: "value",
        name: yAxisName,
        nameLocation: "center",
        nameGap: 45,
        axisLabel: yAxisLabel,
      },
      series: seriesKeys.map((key, idx) => ({
        name: key,
        type: chartType === "scatter" ? "scatter" : chartType,
        data: dataArr.map((d) => d[key]),
        barMaxWidth: 40,
      })),
    };
  }

  // Extract numeric values robustly. Accept any of:
  //   [name, value]                          (array form)
  //   {name, value}                           (canonical object form)
  //   {name, <seriesName>}                    (LLM-named value key, e.g. {name:'A', USD:100})
  // Without the third fallback, single-series bar charts whose value key
  // matches the seriesName render with empty bars.
  const values = dataArr.map((d) => {
    if (Array.isArray(d)) return d[1];
    if (d && "value" in d) return d.value;
    if (d && typeof d === "object") {
      const k = Object.keys(d).find((k) => k !== "name");
      return k ? d[k] : undefined;
    }
    return undefined;
  });

  // Horizontal bar: keep categories on the value-perpendicular axis, swap
  // which axis is `category` vs `value`. xAxisName/yAxisName already reflect
  // the user's intent (xAxis=USD, yAxis=Service for horizontal_bar).
  const categoryAxis = {
    type: "category",
    data: categories,
    name: isHorizontal ? yAxisName : xAxisName,
    nameLocation: "center",
    nameGap: isHorizontal ? 60 : 30,
    axisLabel: isHorizontal
      ? { fontSize: CHART_FONT_CAPTION, color: CHART_INK, fontWeight: CHART_WEIGHT_MEDIUM }
      : xAxisLabel,
  };
  const valueAxis = {
    type: "value",
    name: isHorizontal ? xAxisName : yAxisName,
    nameLocation: "center",
    nameGap: isHorizontal ? 30 : 45,
    axisLabel: yAxisLabel,
  };

  return {
    title: {
      text: title,
      left: "center",
      textStyle: { fontSize: CHART_FONT_LABEL, color: CHART_INK },
    },
    tooltip: { trigger: "axis" },
    color: colors,
    grid: { left: isHorizontal ? 120 : 60, right: 20, bottom: 40, top: 50 },
    xAxis: isHorizontal ? valueAxis : categoryAxis,
    yAxis: isHorizontal ? categoryAxis : valueAxis,
    series: [
      {
        name: seriesName,
        type: chartType === "scatter" ? "scatter" : chartType,
        data: values,
        barMaxWidth: 40,
      },
    ],
  };
}

function sanitizeAdvancedChartOptions(value, isTooltip = false, depth = 0) {
  if (!value || typeof value !== "object" || depth > 30) return;
  if (Array.isArray(value)) {
    for (const item of value)
      sanitizeAdvancedChartOptions(item, isTooltip, depth + 1);
    return;
  }

  const blocked = new Set(["extraCssText", "appendTo", "appendToBody"]);
  for (const key of Object.keys(value)) {
    const childIsTooltip = key === "tooltip";
    // Mirrors the server rule: a string `link` is a clickable URL and `target`
    // only navigates one; sankey/graph `links[].target` is a node name.
    const isDomLink = key === "link" && typeof value[key] === "string";
    const isLinkTarget = key === "target" && "link" in value;
    if (
      blocked.has(key) ||
      isDomLink ||
      isLinkTarget ||
      (isTooltip && key === "formatter")
    ) {
      delete value[key];
      continue;
    }
    if (
      typeof value[key] === "string" &&
      (/^image:\/\//i.test(value[key]) || /javascript:/i.test(value[key]))
    ) {
      delete value[key];
      continue;
    }
    sanitizeAdvancedChartOptions(value[key], childIsTooltip, depth + 1);
  }

  if (isTooltip) {
    value.renderMode = "richText";
    value.confine = true;
  }
}

function needsMapRegistration(opts) {
  if (!opts) return false;
  if (worldMapLoaded) return false;
  // Check for geo config (scatter on world map)
  if (opts.geo) {
    const geos = Array.isArray(opts.geo) ? opts.geo : [opts.geo];
    if (geos.some((g) => g.map === "world")) return true;
  }
  // Check for map series
  if (opts.series) {
    const series = Array.isArray(opts.series) ? opts.series : [opts.series];
    if (series.some((s) => s.type === "map" && s.map === "world")) return true;
  }
  return false;
}

function applyMapDefaults(opts) {
  if (!opts) return;
  // Light gray map styling — fits white chart card
  const lightArea = {
    areaColor: "#f0f0f0",
    borderColor: "#d0d7de",
  };
  if (opts.series) {
    const series = Array.isArray(opts.series) ? opts.series : [opts.series];
    for (const s of series) {
      if (s.type === "map") {
        s.itemStyle = { ...lightArea, ...(s.itemStyle || {}) };
      }
    }
  }
  if (opts.geo) {
    const geos = Array.isArray(opts.geo) ? opts.geo : [opts.geo];
    for (const g of geos) {
      g.itemStyle = { ...lightArea, ...(g.itemStyle || {}) };
    }
  }
  if (opts.visualMap && opts.series) {
    const series = Array.isArray(opts.series) ? opts.series : [opts.series];
    if (
      series.some(
        (s) => s.type === "effectScatter" && s.coordinateSystem === "geo",
      )
    ) {
      const visualMaps = Array.isArray(opts.visualMap)
        ? opts.visualMap
        : [opts.visualMap];
      for (const visualMap of visualMaps) {
        if (visualMap.dimension === undefined) visualMap.dimension = 2;
      }
    }
  }
  if (!opts.backgroundColor) {
    opts.backgroundColor = "transparent";
  }
}

function applyResponsiveChartLayout(opts, width) {
  if (!opts || width >= 420 || !opts.xAxis) return;
  const axes = Array.isArray(opts.xAxis) ? opts.xAxis : [opts.xAxis];
  let wrappedCategory = false;
  for (const axis of axes) {
    if (axis.type !== "category") continue;
    wrappedCategory = true;
    axis.axisLabel = {
      ...(axis.axisLabel || {}),
      interval: 0,
      fontSize: CHART_FONT_CAPTION,
      lineHeight: CHART_LINE_CAPTION,
      formatter: (value) => {
        const text = String(value ?? "");
        if (/\s/.test(text)) return text.trim().split(/\s+/).join("\n");
        return text.length > 14 ? text.slice(0, 12) + "…" : text;
      },
    };
    axis.nameGap = Math.max(Number(axis.nameGap) || 0, 58);
  }
  if (wrappedCategory) {
    const grids = Array.isArray(opts.grid) ? opts.grid : [opts.grid || {}];
    for (const grid of grids)
      grid.bottom = Math.max(Number(grid.bottom) || 0, 78);
    opts.grid = Array.isArray(opts.grid) ? grids : grids[0];
  }
}

// Azure brand palette — keeps the existing white/Azure-blue identity.
// Wow comes from gradients, glow, smooth lines, hover effects and animations,
// not from a different palette.
const WOW_PALETTE = [
  "#0078D4", // Azure Blue (primary)
  "#50E6FF", // Azure Cyan
  "#008575", // Azure Teal
  "#8661C5", // Azure Purple
  "#0063B1", // Azure Dark Blue
  "#00B7C3", // Azure Light Teal
  "#D83B01", // Azure Orange
  "#107C10", // Azure Green
  "#E3008C", // Azure Magenta
  "#FFB900", // Azure Yellow
  "#4F6BED", // Azure Indigo
  "#002050", // Azure Navy
];
const WOW_GRADIENT_STOPS = {
  "#0078D4": ["#50A8F5", "#0078D4"],
  "#50E6FF": ["#9DF1FF", "#00B7C3"],
  "#008575": ["#26C0AD", "#008575"],
  "#8661C5": ["#B49BE0", "#8661C5"],
  "#0063B1": ["#3B8DD5", "#0063B1"],
  "#00B7C3": ["#5DD8E0", "#00B7C3"],
  "#D83B01": ["#FF7A3D", "#D83B01"],
  "#107C10": ["#4CB14C", "#107C10"],
  "#E3008C": ["#F260B6", "#E3008C"],
  "#FFB900": ["#FFD75A", "#FFB900"],
  "#4F6BED": ["#8295F2", "#4F6BED"],
  "#002050": ["#1E4A8C", "#002050"],
};

function wowGradient(hex, vertical = true) {
  const stops = WOW_GRADIENT_STOPS[hex] || [hex, hex];
  // ECharts LinearGradient signature: (x0, y0, x1, y1) in 0..1 space
  // vertical: top → bottom (0,0)→(0,1)
  // horizontal: left → right (0,0)→(1,0)
  const x0 = 0;
  const y0 = 0;
  const x1 = vertical ? 0 : 1;
  const y1 = vertical ? 1 : 0;
  return new echarts.graphic.LinearGradient(x0, y0, x1, y1, [
    { offset: 0, color: stops[0] },
    { offset: 1, color: stops[1] },
  ]);
}

function wowAreaGradient(hex) {
  return new echarts.graphic.LinearGradient(0, 0, 0, 1, [
    { offset: 0, color: hex + "66" },
    { offset: 1, color: hex + "00" },
  ]);
}

// Every chart text uses the app font, whatever the chart's own options name: a
// model-supplied fontFamily or ECharts' sans-serif default would otherwise show
// a second typeface beside the answer.
function forceChartFont(option) {
  if (!option || typeof option !== "object") return;
  option.textStyle = { ...(option.textStyle || {}), fontFamily: CHART_FONT_FAMILY };
  const seen = new Set();
  const visit = (node) => {
    if (!node || typeof node !== "object" || seen.has(node)) return;
    seen.add(node);
    if (Array.isArray(node)) {
      node.forEach(visit);
      return;
    }
    if ("fontFamily" in node) node.fontFamily = CHART_FONT_FAMILY;
    Object.values(node).forEach(visit);
  };
  visit(option);
}

// Wow theme overlay applied to every ECharts option just before setOption.
// Keeps the existing white/Azure-blue look but adds:
//  - vertical gradient bars
//  - smoothed lines with soft glow + area gradients
//  - pie hover lift + scale
//  - rich axis-pointer tooltip with crosshair
//  - staggered entry animations on every series
function applyWowTheme(opts) {
  if (!opts || typeof opts !== "object") return;
  const ink = CHART_INK;
  const inkDim = CHART_INK_MUTED;
  const inkMute = CHART_INK_MUTED;
  const grid = "#eef0f3";
  const tooltipBg = "rgba(255,255,255,0.98)";

  if (opts.backgroundColor === undefined) opts.backgroundColor = "transparent";

  // Override the default palette with Azure brand colors only if not customised
  if (!opts.color || (Array.isArray(opts.color) && opts.color.length <= 1)) {
    opts.color = [...WOW_PALETTE];
  }

  if (opts.title) {
    const titles = Array.isArray(opts.title) ? opts.title : [opts.title];
    for (const t of titles) {
      t.textStyle = {
        color: ink,
        fontWeight: CHART_WEIGHT_SEMIBOLD,
        fontSize: CHART_FONT_LABEL,
        fontFamily: CHART_FONT_FAMILY,
        ...(t.textStyle || {}),
      };
      if (t.subtextStyle)
        t.subtextStyle = {
          color: inkMute,
          fontSize: CHART_FONT_CAPTION,
          fontFamily: CHART_FONT_FAMILY,
          ...t.subtextStyle,
        };
    }
  }
  if (opts.legend) {
    const legends = Array.isArray(opts.legend) ? opts.legend : [opts.legend];
    for (const l of legends) {
      l.textStyle = {
        color: inkDim,
        fontSize: CHART_FONT_CAPTION,
        fontFamily: CHART_FONT_FAMILY,
        ...(l.textStyle || {}),
      };
      l.pageTextStyle = {
        color: inkDim,
        fontSize: CHART_FONT_CAPTION,
        fontFamily: CHART_FONT_FAMILY,
        ...(l.pageTextStyle || {}),
      };
      l.icon = l.icon || "circle";
      l.itemWidth = l.itemWidth || 8;
      l.itemHeight = l.itemHeight || 8;
      l.inactiveColor = l.inactiveColor || "rgba(101,109,118,0.35)";
    }
  }
  if (opts.tooltip) {
    const tts = Array.isArray(opts.tooltip) ? opts.tooltip : [opts.tooltip];
    for (const tt of tts) {
      // Model/tool-controlled labels must never enter an HTML tooltip. Rich
      // text is rendered by ECharts on its canvas/SVG surface and cannot
      // inject DOM, links, or CSS overlays.
      tt.renderMode = "richText";
      tt.confine = true;
      delete tt.extraCssText;
      delete tt.appendTo;
      delete tt.appendToBody;
      tt.backgroundColor = tt.backgroundColor || tooltipBg;
      tt.borderColor = tt.borderColor || "rgba(0,120,212,0.35)";
      tt.borderWidth = tt.borderWidth ?? 1;
      tt.padding = tt.padding ?? 10;
      tt.textStyle = {
        color: ink,
        fontSize: CHART_FONT_LABEL,
        fontFamily: CHART_FONT_FAMILY,
        ...(tt.textStyle || {}),
      };
      // Add axis pointer crosshair on cartesian charts
      if (tt.trigger === "axis" && !tt.axisPointer) {
        tt.axisPointer = {
          type: "line",
          lineStyle: {
            color: "rgba(0,120,212,0.35)",
            width: 1,
            type: "dashed",
          },
          crossStyle: { color: "rgba(0,120,212,0.35)" },
        };
      }
    }
  }
  const axes = ["xAxis", "yAxis", "radiusAxis", "angleAxis"];
  for (const ak of axes) {
    if (!opts[ak]) continue;
    const arr = Array.isArray(opts[ak]) ? opts[ak] : [opts[ak]];
    for (const ax of arr) {
      ax.nameTextStyle = {
        color: inkDim,
        fontSize: CHART_FONT_CAPTION,
        fontFamily: CHART_FONT_FAMILY,
        ...(ax.nameTextStyle || {}),
      };
      ax.axisLabel = {
        color: inkDim,
        fontSize: CHART_FONT_CAPTION,
        fontFamily: CHART_FONT_FAMILY,
        ...(ax.axisLabel || {}),
      };
      ax.axisLine = {
        ...(ax.axisLine || {}),
        lineStyle: {
          color: "#d0d7de",
          ...((ax.axisLine || {}).lineStyle || {}),
        },
      };
      ax.splitLine = {
        ...(ax.splitLine || {}),
        lineStyle: {
          color: grid,
          type: "dashed",
          ...((ax.splitLine || {}).lineStyle || {}),
        },
      };
      ax.axisTick = {
        ...(ax.axisTick || {}),
        lineStyle: {
          color: "#d0d7de",
          ...((ax.axisTick || {}).lineStyle || {}),
        },
      };
    }
  }
  if (opts.visualMap) {
    const vms = Array.isArray(opts.visualMap)
      ? opts.visualMap
      : [opts.visualMap];
    for (const v of vms) {
      v.textStyle = {
        color: inkDim,
        fontSize: CHART_FONT_CAPTION,
        fontFamily: CHART_FONT_FAMILY,
        ...(v.textStyle || {}),
      };
    }
  }
  if (opts.radar) {
    const radars = Array.isArray(opts.radar) ? opts.radar : [opts.radar];
    for (const r of radars) {
      r.axisName = {
        color: inkDim,
        fontSize: CHART_FONT_CAPTION,
        ...(r.axisName || {}),
      };
      r.splitLine = {
        lineStyle: { color: grid },
        ...(r.splitLine || {}),
      };
      r.splitArea = {
        areaStyle: {
          color: ["#f8fafc", "#ffffff"],
        },
        ...(r.splitArea || {}),
      };
      r.axisLine = {
        lineStyle: { color: "#d0d7de" },
        ...(r.axisLine || {}),
      };
    }
  }
  // Calendar/heatmap
  if (opts.calendar) {
    const cals = Array.isArray(opts.calendar) ? opts.calendar : [opts.calendar];
    for (const c of cals) {
      c.itemStyle = {
        borderColor: grid,
        color: "#fafbfc",
        ...(c.itemStyle || {}),
      };
      c.dayLabel = { color: inkDim, ...(c.dayLabel || {}) };
      c.monthLabel = { color: inkDim, ...(c.monthLabel || {}) };
      c.yearLabel = { color: ink, ...(c.yearLabel || {}) };
    }
  }
  // Series-level wow: gradients, glow, elastic stagger, rich emphasis
  if (opts.series) {
    const arr = Array.isArray(opts.series) ? opts.series : [opts.series];
    arr.forEach((s, idx) => {
      const baseColor = pickSeriesColor(s, idx, opts.color);
      decorateSeries(s, baseColor, idx);
    });
  }
}

function pickSeriesColor(s, idx, palette) {
  // Honor an explicit per-series color if the LLM set one
  const explicit =
    (s.itemStyle && s.itemStyle.color) || (s.lineStyle && s.lineStyle.color);
  if (typeof explicit === "string") return explicit;
  const arr = Array.isArray(palette) ? palette : WOW_PALETTE;
  return arr[idx % arr.length];
}

function decorateSeries(s, baseColor, idx) {
  if (!s || typeof s !== "object") return;
  // Animation defaults (gentle stagger)
  if (s.animationDuration === undefined) s.animationDuration = 1100;
  if (s.animationEasing === undefined) s.animationEasing = "cubicOut";
  if (s.animationDelay === undefined) {
    s.animationDelay = (i) => i * 50 + idx * 70;
  }
  if (s.animationDurationUpdate === undefined) s.animationDurationUpdate = 600;

  const t = s.type;
  if (t === "bar") {
    s.itemStyle = {
      color: wowGradient(baseColor, true),
      borderRadius: [6, 6, 0, 0],
      shadowBlur: 8,
      shadowColor: baseColor + "33",
      shadowOffsetY: 2,
      ...(s.itemStyle || {}),
    };
    s.barMaxWidth = s.barMaxWidth || 44;
    s.emphasis = {
      focus: "series",
      itemStyle: {
        shadowBlur: 16,
        shadowColor: baseColor + "88",
      },
      ...(s.emphasis || {}),
    };
  } else if (t === "line") {
    s.lineStyle = {
      width: 3,
      shadowBlur: 6,
      shadowColor: baseColor + "66",
      shadowOffsetY: 2,
      ...(s.lineStyle || {}),
    };
    s.itemStyle = {
      color: baseColor,
      borderColor: "#ffffff",
      borderWidth: 2,
      ...(s.itemStyle || {}),
    };
    s.symbol = s.symbol || "circle";
    s.symbolSize = s.symbolSize ?? 6;
    if (s.smooth === undefined) s.smooth = true;
    if (s.areaStyle === undefined) {
      // Subtle area fill by default for line charts
      s.areaStyle = { color: wowAreaGradient(baseColor) };
    } else if (s.areaStyle) {
      s.areaStyle = {
        color: wowAreaGradient(baseColor),
        ...s.areaStyle,
      };
    }
    s.emphasis = {
      focus: "series",
      scale: 1.35,
      itemStyle: {
        shadowBlur: 12,
        shadowColor: baseColor,
      },
      ...(s.emphasis || {}),
    };
  } else if (t === "pie") {
    s.itemStyle = {
      borderColor: "#ffffff",
      borderWidth: 2,
      borderRadius: 6,
      shadowBlur: 8,
      shadowColor: "rgba(0,120,212,0.18)",
      ...(s.itemStyle || {}),
    };
    if (!s.radius) s.radius = ["45%", "70%"];
    s.label = {
      color: CHART_INK_MUTED,
      fontSize: CHART_FONT_CAPTION,
      ...(s.label || {}),
    };
    s.labelLine = {
      lineStyle: { color: "#d0d7de" },
      ...(s.labelLine || {}),
    };
    s.emphasis = {
      scaleSize: 10,
      itemStyle: {
        shadowBlur: 18,
        shadowColor: "rgba(0,120,212,0.4)",
      },
      label: { show: true, fontSize: CHART_FONT_LABEL, fontWeight: CHART_WEIGHT_SEMIBOLD, color: CHART_INK },
      ...(s.emphasis || {}),
    };
  } else if (t === "scatter" || t === "effectScatter") {
    s.itemStyle = {
      shadowBlur: 6,
      shadowColor: baseColor + "66",
      ...(s.itemStyle || {}),
    };
    s.emphasis = {
      scale: 1.5,
      itemStyle: { shadowBlur: 14, shadowColor: baseColor },
      ...(s.emphasis || {}),
    };
  } else if (t === "funnel") {
    s.itemStyle = {
      borderColor: "#ffffff",
      borderWidth: 2,
      ...(s.itemStyle || {}),
    };
  } else if (t === "map") {
    s.emphasis = {
      itemStyle: {
        areaColor: "rgba(0,120,212,0.25)",
        borderColor: "#0078D4",
        shadowBlur: 8,
        shadowColor: "rgba(0,120,212,0.4)",
      },
      label: { color: CHART_INK, fontWeight: CHART_WEIGHT_SEMIBOLD },
      ...(s.emphasis || {}),
    };
  } else if (t === "heatmap") {
    s.itemStyle = {
      borderColor: "#ffffff",
      borderWidth: 1,
      ...(s.itemStyle || {}),
    };
    s.emphasis = {
      itemStyle: { shadowBlur: 10, shadowColor: "rgba(0,120,212,0.5)" },
      ...(s.emphasis || {}),
    };
  } else if (t === "treemap") {
    s.itemStyle = {
      borderColor: "#ffffff",
      borderWidth: 2,
      gapWidth: 2,
      ...(s.itemStyle || {}),
    };
    s.label = {
      color: "#fff",
      textShadowColor: "rgba(0,0,0,0.4)",
      textShadowBlur: 3,
      ...(s.label || {}),
    };
  } else if (t === "radar") {
    s.lineStyle = {
      width: 2,
      shadowBlur: 6,
      shadowColor: baseColor + "66",
      ...(s.lineStyle || {}),
    };
    s.areaStyle = {
      opacity: 0.2,
      color: baseColor,
      ...(s.areaStyle || {}),
    };
    s.symbol = s.symbol || "circle";
    s.symbolSize = s.symbolSize ?? 5;
  } else if (t === "gauge") {
    s.progress = {
      show: true,
      width: 10,
      itemStyle: {
        color: wowGradient(baseColor, false),
        shadowBlur: 8,
        shadowColor: baseColor + "88",
      },
      ...(s.progress || {}),
    };
    s.axisLine = {
      lineStyle: {
        width: 10,
        color: [[1, "#eef0f3"]],
      },
      ...(s.axisLine || {}),
    };
  }
}

function mountChart(el, chartData) {
  if (!el || el._echarts_mounted) return;
  el._echarts_mounted = true;
  const option = buildEChartsOption(chartData);
  if (!option) return;

  const doMount = () => {
    nextTick(() => {
      if (!el.isConnected) {
        el._echarts_mounted = false;
        return;
      }
      const isMap =
        option._needsMap ||
        !!option.geo ||
        (option.series &&
          Array.isArray(option.series) &&
          option.series.some((s) => s.type === "map"));
      delete option._needsMap;
      if (isMap) {
        el.style.height = "520px";
        resolveMapSeriesNames(option);
      }
      if (el.clientWidth < 2 || el.clientHeight < 2) {
        // ECharts geo creates an inverse layout matrix during setOption. A
        // zero-size first layout makes that matrix singular and throws inside
        // `geo.resize`. Wait for the element's real box instead.
        const sizeObserver = new ResizeObserver(() => {
          if (el.clientWidth >= 2 && el.clientHeight >= 2) {
            sizeObserver.disconnect();
            el._echarts_mounted = false;
            mountChart(el, chartData);
          }
        });
        sizeObserver.observe(el);
        chartResizeObservers.push(sizeObserver);
        return;
      }
      const instance = echarts.init(el, null, {
        renderer: isMap ? "canvas" : "svg",
      });
      applyResponsiveChartLayout(option, el.clientWidth);
      applyWowTheme(option);
      forceChartFont(option);
      if (document.hidden) {
        option.animation = false;
        option.animationDuration = 0;
        option.animationDurationUpdate = 0;
        for (const series of option.series || []) {
          series.animation = false;
          series.animationDuration = 0;
          series.animationDurationUpdate = 0;
          delete series.animationDelay;
          delete series.animationDelayUpdate;
        }
      }
      instance.setOption(option);
      // Keep the renderer surface fluid even where ResizeObserver and browser
      // resize events are suspended. ECharts still performs a true resize when
      // either signal is available; percentage sizing prevents stale overflow
      // in hidden/integrated views between those signals.
      const rendererRoot = el.firstElementChild;
      if (rendererRoot instanceof HTMLElement) {
        rendererRoot.style.width = "100%";
        rendererRoot.style.height = "100%";
        const surface = rendererRoot.querySelector("svg, canvas");
        if (surface instanceof HTMLElement || surface instanceof SVGElement) {
          surface.style.width = "100%";
          surface.style.height = "100%";
        }
      }
      // Log chart rendering to App Insights
      const seriesTypes = (option.series || []).map((s) => s.type).join(",");
      const dataPointCount = (option.series || []).reduce(
        (sum, s) => sum + (Array.isArray(s.data) ? s.data.length : 0),
        0,
      );
      window.__trackAppInsightsTrace?.(
        `Chart rendered: isMap=${isMap} seriesTypes=${seriesTypes} dataPoints=${dataPointCount}`,
        {
          isMap: String(isMap),
          seriesTypes,
          dataPoints: String(dataPointCount),
        },
      );
      chartInstances.push(instance);
      instance.__finopsSize = `${el.clientWidth}x${el.clientHeight}`;
      instance.__finopsChartData = chartData;
      const ro = new ResizeObserver(() => {
        if (
          !el.isConnected ||
          instance.isDisposed?.() ||
          el.clientWidth < 2 ||
          el.clientHeight < 2
        )
          return;
        try {
          instance.resize(
            document.hidden ? { animation: { duration: 0 } } : undefined,
          );
        } catch {}
      });
      ro.observe(el);
      instance.__finopsResizeObserver = ro;
      chartResizeObservers.push(ro);
    });
  };

  if (option._needsMap) {
    ensureWorldMap()
      .then(doMount)
      .catch((error) => {
        window.__trackAppInsightsException?.(error, {
          source: "echarts.world-map",
        });
        replaceWithChartFallback(
          option,
          "World map data could not be loaded. Check browser network and CSP settings.",
        );
        doMount();
      });
  } else {
    doMount();
  }
}

function remountChartInstance(instance) {
  const el = instance.getDom?.();
  if (instance.isDisposed?.() || !el?.isConnected) return;
  const chartData = instance.__finopsChartData;
  instance.__finopsResizeObserver?.disconnect();
  const roIndex = chartResizeObservers.indexOf(instance.__finopsResizeObserver);
  if (roIndex >= 0) chartResizeObservers.splice(roIndex, 1);
  const chartIndex = chartInstances.indexOf(instance);
  if (chartIndex >= 0) chartInstances.splice(chartIndex, 1);
  instance.dispose();
  el._echarts_mounted = false;
  mountChart(el, chartData);
}

function resizeMountedCharts() {
  const resize = () => {
    for (const instance of [...chartInstances]) {
      try {
        const el = instance.getDom?.();
        if (instance.isDisposed?.() || !el?.isConnected) continue;
        const size = `${el.clientWidth}x${el.clientHeight}`;
        if (document.hidden && instance.__finopsSize !== size) {
          remountChartInstance(instance);
        } else {
          instance.resize();
        }
      } catch {}
    }
  };
  if (document.hidden) {
    queueMicrotask(() => queueMicrotask(resize));
    return;
  }
  resize();
  queueMicrotask(() => queueMicrotask(resize));
}

function startChartSizePolling() {
  try {
    chartSizePollWorkerUrl = URL.createObjectURL(
      new Blob(["setInterval(() => postMessage(0), 1000)"], {
        type: "text/javascript",
      }),
    );
    chartSizePollWorker = new Worker(chartSizePollWorkerUrl);
    chartSizePollWorker.addEventListener("message", pollMountedChartSizes);
  } catch {
    chartSizePollTimer = window.setInterval(pollMountedChartSizes, 1000);
  }
}

function stopChartSizePolling() {
  if (chartSizePollTimer) clearInterval(chartSizePollTimer);
  chartSizePollTimer = null;
  chartSizePollWorker?.terminate();
  chartSizePollWorker = null;
  if (chartSizePollWorkerUrl) URL.revokeObjectURL(chartSizePollWorkerUrl);
  chartSizePollWorkerUrl = "";
}

function pollMountedChartSizes() {
  // Final fallback for environments that report document.hidden forever and
  // suppress BOTH window.resize and ResizeObserver (VS Code integrated browser
  // viewport changes do this). Poll only once per second and resize only when
  // the measured box changed; visible browsers normally never enter the body.
  for (const instance of [...chartInstances]) {
    try {
      const el = instance.getDom?.();
      if (
        instance.isDisposed?.() ||
        !el?.isConnected ||
        el.clientWidth < 2 ||
        el.clientHeight < 2
      )
        continue;
      const size = `${el.clientWidth}x${el.clientHeight}`;
      if (instance.__finopsSize === size) continue;
      if (document.hidden) {
        remountChartInstance(instance);
        continue;
      }
      instance.__finopsSize = size;
      instance.resize({
        width: el.clientWidth,
        height: el.clientHeight,
        animation: document.hidden ? { duration: 0 } : undefined,
      });
      const rendererRoot = el.firstElementChild;
      if (rendererRoot instanceof HTMLElement) {
        rendererRoot.style.width = "100%";
        rendererRoot.style.height = "100%";
        const surface = rendererRoot.querySelector("svg, canvas");
        if (surface instanceof HTMLElement || surface instanceof SVGElement) {
          surface.style.width = "100%";
          surface.style.height = "100%";
        }
      }
    } catch {}
  }
}

onBeforeUnmount(() => {
  navigationMedia.removeEventListener("change", updateNavigationLayout);
  disposeMountedCharts();
  if (progressTimer) clearInterval(progressTimer);
  if (jobsTickTimer) clearInterval(jobsTickTimer);
  if (jobsPollTimer) clearInterval(jobsPollTimer);
  stopChartSizePolling();
  document.removeEventListener("click", dismissPopover);
  document.removeEventListener("visibilitychange", onVisibilityChange);
  window.removeEventListener("focus", onWindowFocus);
  window.removeEventListener("resize", resizeMountedCharts);
  messagesEl.value?.removeEventListener("scroll", onMessagesScroll);
  messagesResizeObserver?.disconnect();
  messagesResizeObserver = null;
});

// ── Aggregated tool calls for sidebar ──
// Dedupe by tool-call id. The same tool call can appear in both the
// persisted message history (loaded via /messages on session resume) AND
// in the live stream's toolCalls list when the user navigates away from
// a running session and back. Stream entries reflect the freshest state
// (running spinner, latest result), so they win.
const allToolCalls = computed(() => {
  const byId = new Map();
  const order = [];
  const add = (tc, uidPrefix) => {
    const id = tc.id;
    if (id == null) {
      // Anonymous tool call — keep as-is, no dedupe possible.
      const entry = { ...tc, _uid: `${uidPrefix}-anon-${order.length}` };
      order.push(entry);
      return;
    }
    if (byId.has(id)) {
      // Stream wins over history — overwrite in place, keep ordering stable.
      const idx = byId.get(id);
      order[idx] = { ...tc, _uid: `${uidPrefix}-${id}` };
    } else {
      const entry = { ...tc, _uid: `${uidPrefix}-${id}` };
      byId.set(id, order.length);
      order.push(entry);
    }
  };
  for (const msg of messages.value) {
    if (!msg.toolCalls) continue;
    for (const tc of msg.toolCalls) add(tc, "msg");
  }
  for (const tc of streamToolCalls.value) add(tc, "stream");
  // Append any live cooling-down ghosts at the end so they pin to the top of
  // the reversed sidebar view. They are ephemeral and never get committed.
  // IMPORTANT: pass the original reference (no spread) so toggling
  // tc.expanded in the template mutates the reactive source.
  for (const c of streamCoolers.value) {
    c._uid = c._uid || `cool-${crypto.randomUUID()}`;
    order.push(c);
  }
  return order;
});

// -- Connected sources --
// (moved to reactive state: publicSources, azureApis)

function formatJson(str) {
  try {
    return JSON.stringify(JSON.parse(str), null, 2);
  } catch {
    return str;
  }
}

function highlightJson(str) {
  if (!str) return "";
  const raw = String(str);
  // Try strict JSON pretty-print first
  let pretty = raw;
  try {
    pretty = JSON.stringify(JSON.parse(raw), null, 2);
  } catch {
    // Not valid JSON — try to extract the first JSON object/array within
    const match = raw.match(/[\[{][\s\S]*[\]}]/);
    if (match) {
      try {
        pretty = JSON.stringify(JSON.parse(match[0]), null, 2);
      } catch {
        // leave as raw
      }
    }
  }
  // Highlight as JSON if it now looks like JSON, otherwise plain escape
  const looksLikeJson = /^[\s]*[\[{]/.test(pretty);
  if (looksLikeJson) {
    try {
      return hljs.highlight(pretty, { language: "json", ignoreIllegals: true })
        .value;
    } catch {
      // fall through
    }
  }
  return pretty
    .replace(/&/g, "&amp;")
    .replace(/</g, "&lt;")
    .replace(/>/g, "&gt;");
}

function truncate(str, max) {
  if (!str || str.length <= max) return str;
  return str.slice(0, max) + "\n... (truncated)";
}

// ── Sticky auto-scroll ──────────────────────────────────────────────
// Follow new content ONLY while the user is at (or near) the bottom.
// Scrolling up to read pauses following (no more mid-read yanking);
// scrolling back down — or sending a message — resumes it. A
// ResizeObserver on the content column catches EVERY height change:
// streamed text, the "Thinking" reasoning panel appearing/growing, the
// intent ticker, charts mounting asynchronously, tables rendering, and
// the viewport shrinking (composer autogrow, deck/script cards).
// Watching streamBuffer alone missed all of those.
const stickToBottom = ref(true);
const AUTOSCROLL_SLACK_PX = 96;
// Grace window so a programmatic smooth scroll passing through
// not-at-bottom positions doesn't unstick us mid-animation.
let suppressUnstickUntil = 0;
let messagesResizeObserver = null;

function onMessagesScroll() {
  const el = messagesEl.value;
  if (!el) return;
  const nearBottom =
    el.scrollHeight - el.scrollTop - el.clientHeight <= AUTOSCROLL_SLACK_PX;
  if (nearBottom) {
    stickToBottom.value = true;
  } else if (performance.now() >= suppressUnstickUntil) {
    stickToBottom.value = false;
  }
}

// Sticky follow — instant, and a no-op when the user has scrolled up.
// Instant (not smooth): follow fires on every content growth tick, and
// restarting a smooth animation each tick lags behind the bottom.
function scrollToBottom() {
  if (!stickToBottom.value) return;
  nextTick(() => {
    const el = messagesEl.value;
    if (el && stickToBottom.value && messages.value.length) {
      el.scrollTo({ top: el.scrollHeight, behavior: "instant" });
    }
  });
}

// Deliberate jump — user actions (send, session switch, "jump to
// latest") always land at the bottom and re-arm following. Smooth for
// short hops; instant when far away (a multi-screen smooth crawl is
// dizzying) or when repainting a whole transcript.
function forceScrollToBottom(smooth = false) {
  if (!messages.value.length) {
    nextTick(() => {
      const el = messagesEl.value;
      if (el) el.scrollTo({ top: 0, behavior: "instant" });
    });
    return;
  }
  stickToBottom.value = true;
  nextTick(() => {
    const el = messagesEl.value;
    if (!el) return;
    const distance = el.scrollHeight - el.scrollTop - el.clientHeight;
    // Smooth only for short hops in a VISIBLE document — smooth scrolling
    // is animation-frame driven and never completes in hidden/embedded
    // views, and a multi-screen smooth crawl is dizzying anyway.
    const useSmooth =
      smooth && distance < 2000 && document.visibilityState === "visible";
    suppressUnstickUntil = performance.now() + (useSmooth ? 800 : 150);
    el.scrollTo({
      top: el.scrollHeight,
      behavior: useSmooth ? "smooth" : "instant",
    });
  });
}

watch(() => messages.value.length, scrollToBottom);
// Reactive follow for stream-driven growth. These fire from Vue's
// reactivity (microtasks), so they work even in hidden/background tabs
// where ResizeObserver and rAF delivery are suspended. The RO still
// covers layout-only growth (charts mounting, images, composer resize).
watch(streamBuffer, scrollToBottom);
watch(streamReasoning, scrollToBottom);
watch(streamWriting, scrollToBottom);

watch(streaming, async (val) => {
  if (!val) {
    await nextTick();
    inputEl.value?.focus();
  }
});

// Model text is rendered by the escape-first Markdown module; see markdown.js.
const renderContent = renderMarkdown;

async function sendPrompt(text) {
  if (!props.user || clearing.value) return;
  // Same rule as sendQuestion: never inject a chat question into a job's
  // run log — start a fresh conversation for it.
  if (currentJob.value && !(await newSession())) return;
  input.value = text;
  send();
}

async function editSavedQuestion(messageIndex, continueAssessment = false) {
  if (
    streaming.value ||
    clearing.value ||
    currentJob.value ||
    input.value.trim()
  )
    return;
  const question = messages.value
    .slice(0, messageIndex)
    .findLast((message) => message.role === "user");
  if (!question) return;
  pricingSetupOpen.value = false;
  input.value = question.content + (continueAssessment
    ? "\nKeep the original scope and exclusions. Finish the remaining readable checks, name any gaps and submit the level card only when all required checks have been attempted."
    : "");
  await nextTick();
  autoGrowInput();
  inputEl.value?.focus();
}

async function requestAnalyze() {
  // Wait for any in-flight uploads to finish so the prompt always sees the file.
  if (!(await waitForAttachmentUploads())) return;
  const list = readyAttachments.value;
  if (list.length) {
    const names = list.map((a) => `'${a.fileName}'`).join(", ");
    input.value = `Analyze the uploaded file${list.length > 1 ? "s" : ""} ${names}. Find the biggest cost waste and tell me exactly what to do about it.`;
  } else {
    input.value =
      "Find the biggest cost waste and tell me what to do about it.";
  }
  send();
}

function requestPresentation() {
  input.value = DECK_PROMPT;
  send();
}

function requestScript() {
  input.value = SCRIPT_PROMPT;
  send();
}

async function send(priceSetup = false) {
  const approval = pendingApproval;
  pendingApproval = null;
  if (!props.user || clearing.value) return;
  // Enter can arrive while an upload is still in flight even though the send
  // button is disabled. Hold that one send until every attachment has either
  // completed or failed, and ignore duplicate Enter presses during the wait.
  if (hasPendingUploads.value) {
    if (sendWaitingForUploads) return;
    sendWaitingForUploads = true;
    try {
      if (!(await waitForAttachmentUploads())) return;
    } finally {
      sendWaitingForUploads = false;
    }
  }
  if (!props.user || clearing.value) return;
  const text = input.value.trim();
  if (!text) return;
  const prompt = priceSetup === true && pricingSetupOpen.value ? priceSetupRequest(text) : text;
  // Per-session gate: only block sending another prompt to the SAME session
  // while it is already streaming. Other sessions can keep running in the
  // background.
  const startSessionId = currentSessionId.value;
  if (runningSessions.has(startSessionId || "__pending__")) return;
  const resumedTier = reviewedConsent?.session === startSessionId && reviewedConsent?.question === prompt
    ? reviewedConsent.tier : "";
  const resumedSource = resumedTier ? reviewedConsent.source : "";
  reviewedConsent = null;
  dismissAccess();
  answerReady.value = false;

  // A fresh turn supersedes any transient status pill (resume fallback,
  // busy, working, reconnecting) — the live stream owns the view now.
  clearNotice();
  messages.value.push({ role: "user", content: prompt });
  input.value = "";
  // Image attachments are consumed by THIS message — the backend attaches
  // them as vision input and delists them after send. Mirror that here so
  // the chips don't linger and get "re-sent" visually on the next turn.
  // Data files (CSV/XLSX/…) stay: they remain queryable in later turns.
  const consumedImages = attachments.value.filter(isImageAttachment);
  if (consumedImages.length) {
    attachments.value = attachments.value.filter((a) => !isImageAttachment(a));
    // Remove thumbnail elements before revoking their object URLs; otherwise a
    // fast send races image decoding and logs net::ERR_FILE_NOT_FOUND.
    await nextTick();
    for (const img of consumedImages) {
      if (img.thumbUrl) {
        try {
          URL.revokeObjectURL(img.thumbUrl);
        } catch {}
      }
    }
  }
  nextTick(() => {
    if (inputEl.value) inputEl.value.style.height = "auto";
  });
  // Track this stream's session id locally so we can detect (a) when the
  // user has navigated to a different session mid-stream, and (b) which
  // entry to drop from runningSessions when we finish.
  let streamingId = startSessionId || "__pending__";
  // True while this turn's conversation shows its question in Chats and its
  // generated title has not arrived yet.
  let titlePending = false;
  runningSessions.add(streamingId);
  streamStartedAt.set(streamingId, Date.now());
  // "Is this turn's answer still what the user is looking at?" Deliberately
  // NOT a currentSessionId match: loadSessions() runs in send()'s finally and
  // nulls currentSessionId for ANONYMOUS users, so a real streamingId stopped
  // matching mid-turn and the finished answer was dropped without a trace
  // (production telemetry: 8 of 60 turns committed answerLen=0). Only an
  // explicit navigation — New chat or picking another conversation — should
  // stand the view down, and both bump viewEpoch.
  const startEpoch = viewEpoch;
  const streamState = {
    sid: streamingId,
    streamId: crypto.randomUUID(),
    prompt,
    controller: new AbortController(),
    abortReason: null,
    stopRequest: null,
    stopRequested: false,
    reconcileAbort: false,
    probeVersion: 0,
  };
  activeStreams.set(streamingId, streamState);
  const isActiveView = () => {
    if (viewEpoch !== startEpoch) return false;
    const cur = currentSessionId.value;
    return cur === null || cur === streamingId;
  };
  streamBuffer.value = "";
  streamFailure.value = null;
  resetStreamActivity();
  activeTools.value = [];
  forceScrollToBottom(true);

  const streamAbortController = streamState.controller;
  // Per-stream buckets live in perSessionToolCalls / perSessionCharts keyed
  // by streamingId. Writing through the map (instead of a closure-local
  // array) means the right-rail UI — driven by the streamToolCalls /
  // streamCharts computeds — picks up new tool events even for backgrounded
  // sessions, and the data survives the user switching away and back.
  const ensureBuckets = (sid) => {
    if (!perSessionToolCalls.has(sid)) perSessionToolCalls.set(sid, []);
    if (!perSessionCharts.has(sid)) perSessionCharts.set(sid, []);
  };
  ensureBuckets(streamingId);
  let toolCalls = perSessionToolCalls.get(streamingId);
  let charts = perSessionCharts.get(streamingId);
  let hasDeltas = false;
  let wasBusy = false;
  const assistantMessages = createAssistantMessageStream();
  // The turn's reasoning summary stays open only while the model is still
  // thinking/tooling. As soon as answer text begins, it swoops closed to its
  // toggle and stays user-controlled for the rest of the turn.
  let turnThinking = "";
  let thinkingBreak = false;
  let answerTextStarted = false;
  const artifacts = [];
  const requestedLevel = requestedScoreLevel(prompt);
  let returnedScore = null;
  let streamFollowUpForTurn = null;
  let failureForTurn = null;

  // === TIMING HOOKS ===
  // Captures every meaningful moment of the turn so we can build a flat
  // timing table afterwards. Records: client send, each SSE event arrival
  // (with type/tool), backend phase timings (token.*, session.*, sdk.*,
  // chat.total), tool durations from tool_done.durationMs, and 429 retries
  // from cooling_down. Dumped to console.table + window.__lastTimings
  // when the stream ends.
  const t0 = performance.now();
  const timings = [];
  let watchdogFired = false;
  let lastServerByteAt = Date.now();
  let completionProbeCancelled = false;
  let completionProbeTimer = null;
  let completionProbeStarted = false;
  // App Service can finish a request while Chromium leaves response.body.read()
  // stranded without EOF or AbortError. After 10 s without bytes, ask the
  // authoritative server turn gate. If
  // the gate is closed and the answer is on disk, abort this zombie reader with
  // the reconcile flag; the normal persisted-transcript path repaints it. This
  // is server-state driven — a healthy long reasoning/tool phase remains active
  // and is never aborted.
  const scheduleCompletionProbe = (delay = 5000) => {
    if (!completionProbeCancelled)
      completionProbeTimer = window.setTimeout(probeServerCompletion, delay);
  };
  const probeServerCompletion = async () => {
    if (completionProbeCancelled || !runningSessions.has(streamingId)) return;
    if (Date.now() - lastServerByteAt < 10000) {
      scheduleCompletionProbe();
      return;
    }
    if (!streamingId || streamingId === "__pending__") {
      scheduleCompletionProbe();
      return;
    }
    try {
      const activeRes = await fetch(
        `/api/sessions/${encodeURIComponent(streamingId)}/active`,
      );
      if (activeRes.ok) {
        const { active } = await activeRes.json();
        if (!active) {
          const tail = await fetchPersistedTail(streamingId, normText(prompt));
          if (tail?.matched && tail.answered) {
            window.__trackAppInsightsEvent?.("chat.stream.completedOffStream", {
              sessionId: streamingId,
              streamId: streamState.streamId,
            });
            streamState.reconcileAbort = true;
            streamAbortController.abort();
            return;
          }
        }
      }
    } catch {
      // Best effort only. The existing watchdog/recovery path remains the
      // fallback if this lightweight completion probe cannot reach the server.
    }
    scheduleCompletionProbe();
  };
  const recordTiming = (entry) => {
    timings.push({ t_ms: Math.round(performance.now() - t0), ...entry });
  };
  recordTiming({
    kind: "client",
    phase: "send.start",
    prompt: prompt.slice(0, 60),
  });
  window.__trackAppInsightsEvent?.("chat.stream.start", {
    sessionId: currentSessionId.value || "__pending__",
    streamId: streamState.streamId,
    resumedTier,
    resumedSource,
    model: selectedModel.value || "",
    promptLen: String(prompt.length),
    attachments: String(attachments.value.length + consumedImages.length),
  });

  try {
    const res = await fetch("/api/chat", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        prompt,
        model: selectedModel.value,
        sessionId: currentSessionId.value || undefined,
        approval: approval || undefined,
        fileIds: [...attachments.value, ...consumedImages]
          .filter((attachment) => attachment.fileId && !attachment.error)
          .map((attachment) => attachment.fileId),
        // The user's own clock: "today" and "the last 7 days" are their local dates.
        utcOffsetMinutes: -new Date().getTimezoneOffset(),
        timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone || undefined,
      }),
      signal: streamAbortController.signal,
    });

    if (!res.ok) {
      const failure = await res.json().catch(() => null);
      throw new Error(failure?.error || `Request failed (${res.status})`);
    }
    // The server answers every held change with this turn: the approved one
    // runs, and any other message rejects what was still awaiting approval.
    if (startSessionId) settleChanges(startSessionId, approval);
    const reader = res.body.getReader();
    const decoder = new TextDecoder();
    let buf = "";

    // Inactivity watchdog: if the server restarts mid-turn (deploy, crash),
    // the TCP socket can stay half-open and reader.read() hangs forever —
    // leaving a stuck blinking cursor. No event for 3 minutes (longest quiet
    // stretch of a single LLM round-trip is well under that) ⇒ abort and
    // surface the connection-lost recovery message.
    const WATCHDOG_MS = 180000;
    let watchdogTimer = null;
    const armWatchdog = () => {
      clearTimeout(watchdogTimer);
      watchdogTimer = setTimeout(() => {
        watchdogFired = true;
        try {
          streamAbortController.abort();
        } catch {}
      }, WATCHDOG_MS);
    };
    armWatchdog();

    while (true) {
      const { done, value } = await reader.read();
      if (done) break;
      lastServerByteAt = Date.now();
      armWatchdog();

      buf += decoder.decode(value, { stream: true });
      const lines = buf.split("\n");
      buf = lines.pop() || "";

      for (const line of lines) {
        if (!line.startsWith("data: ")) continue;
        const raw = line.slice(6);
        if (raw === "[DONE]") break;

        let data;
        try {
          data = JSON.parse(raw);
        } catch {
          continue;
        }

        // Capture every SSE event's arrival timestamp for the timing table.
        // Backend-emitted `timing` events are stored verbatim (they carry their
        // own ms measurement); all other events get a client-arrival t_ms.
        if (data.type === "timing") {
          recordTiming({
            kind: "server",
            phase: data.phase,
            server_ms: data.ms,
            extra: data.extra,
          });
        } else if (data.type === "tool_done") {
          recordTiming({
            kind: "event",
            phase: "tool_done",
            tool: data.tool,
            durationMs: data.durationMs,
            success: data.success,
            coverage: data.coverage?.state,
          });
        } else if (data.type === "tool_start") {
          recordTiming({ kind: "event", phase: "tool_start", tool: data.tool });
        } else if (data.type === "cooling_down") {
          // eslint-disable-next-line no-console
          console.log("[SSE cooling_down arrived]", data);
          recordTiming({
            kind: "event",
            phase: "cooling_down",
            attempt: data.attempt,
            waitSec: data.waitSeconds,
          });
        } else if (data.type === "delta") {
          if (!timings.some((x) => x.phase === "first_delta")) {
            recordTiming({ kind: "event", phase: "first_delta" });
            window.__trackAppInsightsEvent?.("chat.stream.firstDelta", {
              sessionId: streamingId,
              streamId: streamState.streamId,
              ms: String(Math.round(performance.now() - t0)),
            });
          }
        } else if (data.type !== "message" && data.type !== "ping") {
          recordTiming({ kind: "event", phase: data.type });
        }

        // Routing/sidebar events are handled regardless of which session the
        // user is currently viewing. Everything else is gated on isActiveView()
        // below so a backgrounded stream keeps draining bytes (the server
        // needs us to keep reading) without polluting the foreground view.
        const routingEvent =
          data.type === "session" ||
          data.type === "session_title" ||
          data.type === "timing";
        // Tool / chart / completion-marker events go into the per-session
        // map so a backgrounded stream still accumulates state and the user
        // sees a complete tool list when they switch back. Only delta/text
        // and intent ticker events are gated on the active view (their UI
        // lives in shared single-value refs that can only show one stream).
        const sessionScopedEvent =
          data.type === "tool_start" ||
          data.type === "tool_done" ||
          data.type === "cost_progress" ||
          data.type === "cooling_down" ||
          data.type === "chart" ||
          data.type === "html_ready" ||
          data.type === "script_ready" ||
          data.type === "maturity_score" ||
          data.type === "consent_required" ||
          data.type === "approval_required" ||
          data.type === "follow_up";
        if (!routingEvent && !sessionScopedEvent && !isActiveView()) continue;

        switch (data.type) {
          case "session":
            // Backend echoes the active sessionId at the start of each chat.
            // Swap our local streamingId/runningSessions key from the
            // "__pending__" sentinel (or stale id) to the real id so the
            // pulsing dot follows the right row.
            if (data.id) {
              window.__trackAppInsightsEvent?.("chat.stream.bound", {
                sessionId: data.id,
                streamId: streamState.streamId,
                requestId: data.requestId || "",
              });
              if (streamingId !== data.id) {
                const priorStreamingId = streamingId;
                runningSessions.delete(streamingId);
                // Migrate any tool/chart events that arrived under the
                // "__pending__" sentinel into the real session bucket so
                // the right-rail UI stays continuous across the id swap.
                const pendingTools = perSessionToolCalls.get(streamingId);
                const pendingCharts = perSessionCharts.get(streamingId);
                if (pendingTools && pendingTools.length) {
                  perSessionToolCalls.set(data.id, pendingTools);
                }
                if (pendingCharts && pendingCharts.length) {
                  perSessionCharts.set(data.id, pendingCharts);
                }
                perSessionToolCalls.delete(streamingId);
                perSessionCharts.delete(streamingId);
                perSessionArtifacts.delete(streamingId);
                if (artifacts.length) perSessionArtifacts.set(data.id, [...artifacts]);
                const startedAt = streamStartedAt.get(streamingId);
                streamStartedAt.delete(streamingId);
                streamingId = data.id;
                streamStartedAt.set(streamingId, startedAt ?? Date.now());
                activeStreams.delete(priorStreamingId);
                streamState.sid = data.id;
                activeStreams.set(streamingId, streamState);
                runningSessions.add(streamingId);
                ensureBuckets(streamingId);
                toolCalls = perSessionToolCalls.get(streamingId);
                charts = perSessionCharts.get(streamingId);
              }
              // Only move the user's view to the new id if they haven't
              // navigated away to a different session in the meantime.
              if (
                currentSessionId.value === null ||
                currentSessionId.value === startSessionId
              ) {
                currentSessionId.value = data.id;
              }
              // Before this event, /active could legitimately be false and an
              // older identical prompt could match the persisted tail. Start
              // the completion probe only after the backend has claimed the
              // durable turn gate and announced its session.
              if (!completionProbeStarted) {
                completionProbeStarted = true;
                scheduleCompletionProbe(10000);
              }
              if (streamState.stopRequested) requestServerStop(streamState);
              titlePending =
                showRunningConversation(data.id, prompt) || titlePending;
            }
            break;

          case "session_title": {
            if (data.id === streamingId) titlePending = false;
            const idx = sessions.value.findIndex((s) => s.id === data.id);
            if (idx >= 0) {
              const updated = { ...sessions.value[idx], summary: data.title };
              sessions.value = [
                ...sessions.value.slice(0, idx),
                updated,
                ...sessions.value.slice(idx + 1),
              ];
            } else {
              // New session not yet in sidebar — prepend a stub row.
              unlistedSessionIds.add(data.id);
              sessions.value = [
                {
                  id: data.id,
                  summary: data.title,
                  modified: new Date().toISOString(),
                },
                ...sessions.value,
              ];
            }
            break;
          }

          case "delta":
            thinkingBreak = true;
            if (isActiveView()) {
              reasoningSegment.value = "";
              streamWriting.value = true;
              if (!answerTextStarted && streamReasoning.value) {
                reasoningOpen.value = false;
              }
            }
            answerTextStarted = true;
            {
              const completeText = assistantMessages.append(
                data.content,
                data.messageId,
              );
              if (isActiveView()) {
                const displayedAndQueued = streamBuffer.value + pendingText;
                if (completeText.startsWith(displayedAndQueued)) {
                  enqueueText(completeText.slice(displayedAndQueued.length));
                } else {
                  if (textAnimFrame) cancelAnimationFrame(textAnimFrame);
                  textAnimFrame = null;
                  pendingText = "";
                  streamBuffer.value = completeText;
                }
              }
            }
            hasDeltas = true;
            break;

          case "reasoning":
            // Reasoning summary: shown above the answer for the whole turn,
            // and its newest **heading** becomes the live status.
            if (data.content) {
              const lead = thinkingBreak && turnThinking ? "\n\n" : "";
              thinkingBreak = false;
              turnThinking = (turnThinking + lead + data.content).slice(
                -MAX_THINKING_CHARS,
              );
              if (isActiveView()) {
                streamReasoning.value = turnThinking;
                reasoningSegment.value = (
                  reasoningSegment.value + data.content
                ).slice(-1500);
                streamWriting.value = false;
              }
            }
            break;

          case "busy":
            // Server rejected this prompt because a turn is already running in
            // this session. The optimistic user bubble was never accepted —
            // remove it, put the text back in the composer for a easy retry,
            // and surface the notice. The earlier turn keeps going.
            if (isActiveView()) {
              wasBusy = true;
              for (let li = messages.value.length - 1; li >= 0; li--) {
                const m = messages.value[li];
                if (m.role === "user" && m.content === prompt) {
                  messages.value.splice(li, 1);
                  break;
                }
              }
              if (!input.value.trim()) input.value = prompt;
              setNotice("busy", `⏳ ${data.message}`);
              // Attach to the turn that is still running so this view offers
              // Stop and shows its progress instead of only "try again".
              const busySid =
                typeof data.sessionId === "string" && data.sessionId
                  ? data.sessionId
                  : streamingId;
              if (busySid !== "__pending__" && busySid === currentSessionId.value)
                attachToServerTurn(busySid);
            }
            break;

          case "message":
            if (typeof data.content === "string" && data.content.trim()) {
              const completeText = assistantMessages.complete(
                data.content,
                data.messageId,
              );
              if (isActiveView()) {
                if (textAnimFrame) cancelAnimationFrame(textAnimFrame);
                textAnimFrame = null;
                pendingText = "";
                streamBuffer.value = completeText;
                reasoningSegment.value = "";
                streamWriting.value = true;
                if (!answerTextStarted && streamReasoning.value) {
                  reasoningOpen.value = false;
                }
              }
              answerTextStarted = true;
              thinkingBreak = true;
              hasDeltas = true;
            }
            break;

          case "tool_start":
            assistantMessages.toolBoundary();
            thinkingBreak = true;
            activeTools.value = [...activeTools.value, data.tool];
            {
              const existingIdx = toolCalls.findIndex((t) => t.id === data.id);
              if (existingIdx >= 0) {
                console.warn(
                  "[tool_start] duplicate id, skipping push",
                  data.id,
                  data.tool,
                  data.args,
                );
              } else {
                console.log(
                  "[tool_start]",
                  data.id,
                  data.tool,
                  typeof data.args === "string"
                    ? data.args.slice(0, 120)
                    : JSON.stringify(data.args || {}).slice(0, 120),
                );
                toolCalls.push({
                  id: data.id,
                  tool: data.tool,
                  args: data.args || null,
                  result: null,
                  error: null,
                  success: null,
                  durationMs: null,
                  done: false,
                  expanded: false,
                });
              }
            }
            // Reseat the map entry so the reactive Map notifies — the
            // streamToolCalls computed re-derives off this map, so all
            // viewers of this session (now or later) see the update.
            perSessionToolCalls.set(streamingId, [...toolCalls]);
            toolCalls = perSessionToolCalls.get(streamingId);
            if (isActiveView()) {
              reasoningSegment.value = "";
              streamWriting.value = false;
            }
            break;

          case "cost_progress": {
            const tc = toolCalls.find((item) => item.id === data.toolCallId && item.tool === "QueryAzure" && !item.done);
            if (tc && data.checkedScopes > (tc.costProgress?.checkedScopes || 0)) {
              tc.costProgress = data;
              perSessionToolCalls.set(streamingId, [...toolCalls]);
              toolCalls = perSessionToolCalls.get(streamingId);
            }
            break;
          }
          case "tool_done":
            activeTools.value = activeTools.value.filter(
              (t) => t !== data.tool,
            );
            {
              const tc = toolCalls.find((t) => t.id === data.id);
              if (tc) {
                tc.done = true;
                tc.coverage = toolCoverage(data);
                tc.durationMs = data.durationMs;
                tc.result = data.result || null;
                tc.error = data.error || null;
                tc.cooling = null;
              }
            }
            perSessionToolCalls.set(streamingId, [...toolCalls]);
            toolCalls = perSessionToolCalls.get(streamingId);
            if (isActiveView()) streamWriting.value = false;
            perSessionCoolers.set(
              streamingId,
              (perSessionCoolers.get(streamingId) || []).filter(
                (item) => item.toolCallId !== data.id,
              ),
            );
            if (
              isActiveView() &&
              sessionNotice.value?.progress?.toolCallId === data.id
            )
              clearNotice("cost_retry", "request_retry", "request_wait");
            if (
              data.tool === "SuggestFollowUp" &&
              data.success &&
              data.result
            ) {
              try {
                const fu = JSON.parse(data.result);
                if (fu.label && fu.prompt) {
                  streamFollowUpForTurn = fu;
                  if (isActiveView()) streamFollowUp.value = fu;
                }
              } catch {}
            }
            break;

          case "chart":
            charts.push(data.options);
            perSessionCharts.set(streamingId, [...charts]);
            charts = perSessionCharts.get(streamingId);
            if (isActiveView()) scrollToBottom();
            break;

          case "cooling_down": {
            progressNow.value = Date.now();
            const pendingTools = toolCalls.filter((tool) => !tool.done);
            const inFlight =
              pendingTools.find((tool) => tool.id === data.toolCallId) ||
              (pendingTools.length === 1 ? pendingTools[0] : null);
            const service = inFlight
              ? friendlyToolLabel({ ...inFlight, cooling: null })
              : data.tool || "Service";
            const progress = createRequestProgress(
              data,
              progressNow.value,
              service,
            );
            progress.toolCallId ||= inFlight?.id || null;
            const list = perSessionCoolers.get(streamingId) || [];
            const key = `${progress.toolCallId || progress.tool.replace(/ \(slow\)$/, "")}|${progress.url}`;
            const existing = list.find((c) => c._key === key);
            if (existing) {
              Object.assign(existing, progress);
            } else {
              list.push({
                _uid: `c-${Date.now()}-${crypto.randomUUID().slice(0, 4)}`,
                _key: key,
                _isCooler: true,
                ...progress,
                expanded: false,
                done: false,
              });
            }
            perSessionCoolers.set(streamingId, [...list]);
            if (isActiveView())
              setNotice(
                progress.status === 0
                  ? "request_wait"
                  : progress.willRetry
                    ? "cost_retry"
                    : "cost_cooldown",
                "",
                progress,
              );
            if (inFlight) {
              inFlight.cooling = progress;
              perSessionToolCalls.set(streamingId, [...toolCalls]);
              toolCalls = perSessionToolCalls.get(streamingId);
            }
            break;
          }

          case "html_ready":
          case "script_ready":
            if (artifacts.some((file) => file.fileId === data.fileId)) break;
            artifacts.push({
              ...data,
              createdAt: new Date().toLocaleString(undefined, {
                dateStyle: "medium",
                timeStyle: "short",
              }),
            });
            perSessionArtifacts.set(streamingId, [...artifacts]);
            if (isActiveView()) scrollToBottom();
            break;

          case "maturity_score":
            try {
              const level = data.level?.toLowerCase();
              if (
                level &&
                (level === "crawl" ||
                  level === "walk" ||
                  level === "run" ||
                  level === "playbook")
              ) {
                const scores =
                  typeof data.scores === "string"
                    ? JSON.parse(data.scores)
                    : data.scores;
                if (Array.isArray(scores) && scores.length) {
                  returnedScore = level;
                  if (isActiveView()) maturityScores[level] = scores;
                }
              }
            } catch {
              if (isActiveView()) setNotice("info", "The score could not be read.");
            }
            break;

          case "follow_up":
            if (data.followUp?.label && data.followUp?.prompt) {
              streamFollowUpForTurn = data.followUp;
              if (isActiveView()) streamFollowUp.value = data.followUp;
            }
            break;

          case "consent_required": {
            const actions = allowedConsentActions(data.actions);
            sessionConsentActions.set(streamingId, allowedConsentActions([
              ...(sessionConsentActions.get(streamingId) || []), ...actions,
            ]));
            for (const action of actions)
              markConsentNeeded(consentActionKey(action.href));
            break;
          }

          case "approval_required":
            rememberChange(streamingId, data.change);
            break;

          case "error":
            if (data.code === "approval_stale" && approval) {
              const stale = (sessionChanges.get(streamingId) || []).find(
                (item) => item.requestId === approval.requestId,
              );
              if (stale) stale.status = "expired";
            }
            failureForTurn = describeTurnFailure(
              data.message,
              data.code === "empty_result" ? "empty" : "error",
            );
            if (isActiveView()) {
              flushText();
              streamFailure.value = failureForTurn;
              scrollToBottom();
            }
            break;

          case "timing":
            // Already captured above; no UI action needed.
            break;
        }
      }
    }

    // Flush any remaining animated text before saving
    if (isActiveView()) flushText();

    // Clean up final message: strip transient thinking lines only. Do not try
    // to "repair" punctuation: replacing every `.<uppercase>` corrupts valid
    // Azure identifiers (for example MDE.Linux), versions, and hostnames, and
    // can split an otherwise valid markdown table into raw pipe text.
    const clean = assistantMessages
      .text()
      .replace(/\n*\*[A-Z][^*]{3,60}\.{3}\*\n*/g, "\n")
      .replace(/^\n+/, "")
      .trim();
    const msgObj = {
      role: "assistant",
      content: clean,
      thinking: turnThinking.trim() || null,
      thinkingOpen: false,
      toolCalls: toolCalls.map((tc) => ({ ...tc, expanded: false })),
      charts: [...charts],
      artifacts,
      unfinishedScore: failureForTurn || returnedScore === requestedLevel ? null : requestedLevel,
      followUp: streamFollowUpForTurn ? { ...streamFollowUpForTurn } : null,
    };
    // Only commit the assistant message into the visible message list if
    // the user is still viewing this stream's session. Otherwise the
    // server has already persisted it and the user will see it via the
    // /messages reload when they navigate back.
    const hasRenderableAnswer =
      clean.length > 0 || charts.length > 0 || artifacts.length > 0;
    let recoveredEmptyTerminal = false;
    if (
      !hasRenderableAnswer &&
      !failureForTurn &&
      isActiveView() &&
      streamingId &&
      streamingId !== "__pending__"
    ) {
      // Some browser/proxy failures deliver EOF but omit the final message
      // frames. The backend persists the authoritative transcript before the
      // request completes, so check it once before claiming nothing returned.
      const tail = await fetchPersistedTail(streamingId, normText(prompt));
      if (tail?.matched && tail.answered) {
        runningSessions.delete(streamingId);
        recoveredEmptyTerminal = await reloadSessionTranscript(streamingId, true);
        if (recoveredEmptyTerminal)
          window.__trackAppInsightsEvent?.("chat.stream.emptyRecovered", {
            sessionId: streamingId, streamId: streamState.streamId,
          });
      }
    }
    if (isActiveView()) {
      if (
        !hasRenderableAnswer &&
        !failureForTurn &&
        !recoveredEmptyTerminal &&
        !wasBusy
      ) {
        // Turn ended with nothing to render. Pushing the empty bubble here is
        // what makes it look like the app swallowed the question — the single
        // most-reported symptom. Say it plainly instead so the user can retry.
        setNotice(
          "empty",
          "⚠️ That turn finished without an answer — nothing was returned. Please try again.",
        );
      } else if (hasRenderableAnswer) {
        console.log(
          "[push assistant] live-stream commit. content length=",
          clean.length,
          "first 80=",
          clean.slice(0, 80),
          "messages.length now=",
          messages.value.length + 1,
        );
        messages.value.push(msgObj);
        if (document.hidden && !failureForTurn) answerReady.value = true;
      }
      if (failureForTurn) {
        messages.value.push({
          role: "system",
          content: failureForTurn.text,
          terminalStatus: "error",
          failure: failureForTurn,
          toolCalls: hasRenderableAnswer ? [] : msgObj.toolCalls,
        });
      }
    }
    window.__trackAppInsightsEvent?.("chat.stream.done", {
      sessionId: streamingId,
      streamId: streamState.streamId,
      delivery: !isActiveView() ? "switched_away"
        : wasBusy ? "busy"
        : failureForTurn ? "error"
        : recoveredEmptyTerminal ? "recovered"
        : !hasRenderableAnswer ? "empty"
        : document.hidden ? "unseen" : "rendered",
      elapsedMs: String(Math.round(performance.now() - t0)),
      answerLen: String(clean.length),
      toolCount: String(toolCalls.length),
      fileCount: String(artifacts.length),
      committedToView: String(isActiveView()),
      hadDeltas: String(hasDeltas),
      renderable: String(
        hasRenderableAnswer || recoveredEmptyTerminal || !!failureForTurn,
      ),
    });
  } catch (err) {
    // Was this abort OUR zombie-recovery (frozen background tab) rather than
    // the user pressing Stop? If so, fall through to the recovery path.
    const wasReconcileAbort = streamState.reconcileAbort;
    streamState.reconcileAbort = false;
    const abortReason = streamState.abortReason;
    const pendingStopRequest = streamState.stopRequest;
    if (
      err.name === "AbortError" &&
      abortReason === "stop" &&
      !watchdogFired &&
      !wasReconcileAbort
    ) {
      // Wait for AbortAsync to settle, then let the persisted transcript win a
      // completion race. A user can press Stop after the server has already
      // committed the final answer but before a stranded SSE reader sees EOF;
      // replacing that real answer with a stopped marker is dishonest.
      const stopResult = await pendingStopRequest;
      const resolvedSid = streamState.sid || streamingId;
      const tail =
        stopResult?.alreadyCompleted &&
        resolvedSid &&
        resolvedSid !== "__pending__"
          ? await fetchPersistedTail(resolvedSid, normText(prompt))
          : null;
      if (tail?.matched && tail.answered && isActiveView()) {
        runningSessions.delete(streamingId);
        await reloadSessionTranscript(resolvedSid, true);
        window.__trackAppInsightsEvent?.("chat.stream.stopRaceRecovered", {
          sessionId: resolvedSid,
          streamId: streamState.streamId,
        });
      } else if (stopResult?.stopped === true) {
        // The server confirmed the run stopped. Keep any partial
        // text and remember the terminal intent across reloads.
        window.__trackAppInsightsEvent?.("chat.stream.stopped", {
          sessionId: streamingId,
          streamId: streamState.streamId,
          elapsedMs: String(Math.round(performance.now() - t0)),
          partialLen: String(streamBuffer.value.length),
        });
        markTurnStopped(resolvedSid, prompt);
        if (isActiveView()) {
          if (streamBuffer.value || artifacts.length) {
            messages.value.push({
              role: "assistant",
              content: streamBuffer.value + "\n\n*(generation stopped)*",
              thinking: turnThinking.trim() || null,
              thinkingOpen: false,
              toolCalls: toolCalls.map((tc) => ({ ...tc, expanded: false })),
              charts: [...charts],
              artifacts,
            });
          } else {
            messages.value.push({
              role: "system",
              content: STOPPED_MARKER_TEXT,
            });
          }
        }
      } else {
        // A failed/pending Stop is not a stopped turn. The server may still be
        // generating or may already have persisted a final answer, so converge
        // through the normal authoritative transcript recovery path.
        runningSessions.delete(streamingId);
        tryRecoverPersistedAnswer(resolvedSid, prompt, streamState.streamId);
      }
    } else if (err.name === "AbortError" && abortReason === "discard") {
      // Clear/logout intentionally discarded this stream. Do not mark it as
      // stopped and do not recover it into the freshly reset view.
    } else if (isActiveView()) {
      window.__trackAppInsightsEvent?.("chat.stream.severed", {
        sessionId: streamingId,
        streamId: streamState.streamId,
        elapsedMs: String(Math.round(performance.now() - t0)),
        watchdogFired: String(watchdogFired),
        reconcileAbort: String(wasReconcileAbort),
        errName: err?.name || "",
        partialLen: String(streamBuffer.value.length),
      });
      // A severed SSE stream usually means the app restarted mid-turn (deploy,
      // scale event, crash) OR the tab was backgrounded and the browser froze /
      // dropped the fetch. Unless the app itself restarted, the turn keeps running
      // and persists the answer after a disconnect, so recover it from the server.
      // Drop this session from runningSessions FIRST so the
      // transcript reload keeps (doesn't discard) the persisted trailing answer.
      runningSessions.delete(streamingId);
      // Fire-and-forget: the poller watches the persisted transcript for up to
      // the backend's full 15-min turn budget and converges the view itself —
      // either the recovered answer, or an actionable "Connection lost — Retry"
      // if the turn never lands. NOT awaited, so send()'s finally can reset the
      // composer immediately and a brand-new turn isn't blocked behind a long
      // poll (a mega-turn like "score every region × subscription" persists
      // nothing until the very end, so this can legitimately run for minutes).
      tryRecoverPersistedAnswer(streamingId, prompt, streamState.streamId);
    }
  } finally {
    completionProbeCancelled = true;
    if (completionProbeTimer) clearTimeout(completionProbeTimer);
    runningSessions.delete(streamingId);
    streamStartedAt.delete(streamingId);
    streamState.probeVersion++;
    for (const [sid, state] of activeStreams) {
      if (state === streamState) activeStreams.delete(sid);
    }

    // === TIMING DUMP ===
    // Stash on window for easy copy-paste; print a flat table to the
    // devtools console so we can eyeball where the time went.
    recordTiming({ kind: "client", phase: "send.end" });
    try {
      window.__lastTimings = timings;
      window.__lastTimingsPrompt = prompt;
      // eslint-disable-next-line no-console
      console.groupCollapsed(
        `[timing] ${prompt.slice(0, 60)} — ${timings.length} events, total ${timings[timings.length - 1]?.t_ms ?? 0}ms`,
      );
      // eslint-disable-next-line no-console
      console.table(timings);
      // eslint-disable-next-line no-console
      console.groupEnd();
    } catch {}
    // Only wipe the live-stream UI refs if this stream's session is still
    // the foreground view. If the user navigated to a different session,
    // those refs reflect *that* session's state and must not be touched.
    // Stream is done — the persisted assistant message snapshot owns
    // toolCalls/charts now, so drop the live bucket for this session
    // unconditionally. Doing this regardless of isActiveView() keeps the
    // per-session map from accumulating stale entries when the user is
    // viewing a different tab at completion.
    perSessionToolCalls.delete(streamingId);
    perSessionCharts.delete(streamingId);
    perSessionArtifacts.delete(streamingId);
    // Discard any lingering cooling-down ghosts — they're stream-scoped only.
    const lingering = perSessionCoolers.get(streamingId) || [];
    for (const c of lingering) {
      if (c._timer) clearTimeout(c._timer);
    }
    perSessionCoolers.delete(streamingId);
    if (isActiveView()) {
      clearNotice("cost_retry", "request_retry", "request_wait");
      flushText();
      streamBuffer.value = "";
      streamFailure.value = null;
      activeTools.value = [];
      streamFollowUp.value = null;
      resetStreamActivity();
      nextTick(() => inputEl.value?.focus());
    }
    // Refresh the Conversations sidebar so the new/updated summary shows up.
    loadSessions();
    // A title still being generated when the stream closed is saved on the
    // server; pick it up once it has had time to finish.
    if (titlePending) setTimeout(loadSessions, 8000);
    if (availableModels.value.length <= 1) {
      try {
        const mr = await fetch("/api/models");
        if (mr.ok) {
          const models = await mr.json();
          if (Array.isArray(models) && models.length > 0) {
            availableModels.value = models
              .map((m) => m.id || m.name || m)
              .filter(Boolean);
          }
        }
      } catch {}
    }
  }
}
</script>

<style scoped>
/* ===== Modern, smooth scrollbars (all scrollables) ===== */
:deep(*) {
  scrollbar-width: thin;
  scrollbar-color: rgba(136, 136, 136, 0.2) transparent;
}
:deep(*::-webkit-scrollbar) {
  width: 6px;
  height: 6px;
}
:deep(*::-webkit-scrollbar-track) {
  background: transparent;
}
:deep(*::-webkit-scrollbar-thumb) {
  background: rgba(136, 136, 136, 0.2);
  border-radius: 999px;
  transition: background 0.15s;
}
:deep(*::-webkit-scrollbar-thumb:hover) {
  background: rgba(136, 136, 136, 0.4);
}
:deep(*::-webkit-scrollbar-corner) {
  background: transparent;
}
/* ── Layout shell ── */
.chat-view {
  --portal-header-height: 48px;
  display: flex;
  flex-direction: column;
  height: 100%;
  min-height: 0;
  overflow: hidden;
  background: var(--bg);
  color: var(--ink);
  font-size: var(--text-body-size);
  line-height: var(--text-body-line);
}
.portal-body {
  display: flex;
  flex-direction: row;
  flex: 1;
  min-height: 0;
  overflow: hidden;
}

/* ── Minimal top bar ── */
.portal-header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  height: var(--portal-header-height);
  background: var(--brand-gradient);
  color: #fff;
  padding: 0 12px;
  flex-shrink: 0;
  z-index: 100;
  position: relative;
  border-bottom: 1px solid var(--on-brand-line);
}

.portal-trustline-dot {
  width: 6px;
  height: 6px;
  border-radius: 50%;
  background: var(--accent);
  flex-shrink: 0;
  opacity: 0.85;
}
.portal-trustline-sep {
  opacity: 0.5;
  display: inline-flex;
  align-items: center;
  line-height: 1;
}
.portal-trustline-item {
  display: inline-flex;
  align-items: center;
  line-height: 1;
  transform: translateY(-1px);
}
.portal-trustline-link {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  font-size: var(--text-label-size);
  line-height: 1;
  color: inherit;
  text-decoration: none;
  opacity: 0.95;
  transition:
    color var(--motion-fast),
    background var(--motion-fast),
    opacity var(--motion-fast);
  padding: 6px 10px;
  border-radius: var(--radius);
}
.portal-trustline-link svg {
  display: block;
}
.portal-trustline-link:hover {
  color: #fff;
  background: var(--on-brand-hover);
  opacity: 1;
}
@media (max-width: 520px) {
  .portal-header-left {
    gap: 8px;
  }
  .portal-trustline-link span {
    display: none;
  }
}
.portal-header-left {
  display: flex;
  align-items: center;
  gap: 10px;
}
.portal-burger {
  width: 36px;
  height: 36px;
  background: transparent;
  border: none;
  color: #fff;
  cursor: pointer;
  padding: 0;
  border-radius: 50%;
  display: flex;
  align-items: center;
  justify-content: center;
  transition:
    background var(--motion-fast),
    color var(--motion-fast),
    transform var(--motion-fast);
}
.portal-burger:hover {
  background: var(--on-brand-hover);
  color: #fff;
}
.portal-burger:active {
  transform: scale(0.96);
}
.sidebar-backdrop {
  display: none;
}
.portal-title {
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 500;
  color: #fff;
}
.portal-readonly-badge {
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-weight: 500;
  color: var(--text-muted);
  background: var(--tint);
  border: 1px solid var(--border);
  border-radius: var(--radius);
  padding: 1px 6px;
  margin-left: 8px;
  cursor: default;
}
.portal-header-right {
  display: flex;
  align-items: center;
  gap: 4px;
}
.portal-build-badge {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  margin-right: 4px;
  padding: 4px 10px;
  border: 1px solid var(--on-brand-line);
  border-radius: var(--radius);
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-weight: 500;
  background: var(--on-brand-fill);
  color: #fff;
  white-space: nowrap;
}
.portal-build-badge--preview {
  background: #ffb900;
  border-color: rgba(31, 31, 31, 0.16);
  color: var(--ink);
}
.portal-build-badge-sep {
  opacity: 0.6;
}
.portal-build-badge-branch {
  font-family: inherit;
  max-width: 160px;
  overflow: hidden;
  text-overflow: ellipsis;
}
/* Phones keep the top bar on one line: the badge shows only its build. */
@media (max-width: 600px) {
  .portal-build-badge-branch,
  .portal-build-badge-sep {
    display: none;
  }
}
/* "Have feedback?": outlined on the brand bar so it reads as a button. */
.portal-feedback {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  margin-right: 4px;
  padding: 5px 12px;
  border: 1px solid var(--on-brand-line);
  border-radius: var(--radius);
  background: var(--on-brand-fill);
  font: inherit;
  font-size: var(--text-label-size);
  line-height: 1;
  font-weight: 500;
  color: #fff;
  white-space: nowrap;
  cursor: pointer;
  transition: background var(--motion-fast);
}
.portal-feedback:hover {
  background: var(--on-brand-hover);
}
.portal-feedback:focus-visible {
  outline: 2px solid #fff;
  outline-offset: 2px;
}
.portal-feedback-short {
  display: none;
}
@media (max-width: 600px) {
  .portal-feedback-long {
    display: none;
  }
  .portal-feedback-short {
    display: inline;
  }
}

.sidebar-new-chat,
.new-chat-control {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: 8px;
  min-height: 36px;
  border: 1px solid var(--border);
  border-radius: var(--radius);
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 500;
  font-family: inherit;
  cursor: pointer;
  transition:
    background var(--motion-fast),
    border-color var(--motion-fast),
    color var(--motion-fast);
}
.sidebar-new-chat {
  width: calc(100% - 24px);
  margin: 6px 12px 10px;
  padding: 8px 12px;
  background: var(--surface);
  color: var(--ink);
  box-shadow: none;
}
.sidebar-new-chat:hover:not(:disabled),
.new-chat-control:hover:not(:disabled) {
  background: var(--hover);
  border-color: var(--border);
}
.sidebar-new-chat:disabled,
.new-chat-control:disabled {
  opacity: 0.55;
  cursor: not-allowed;
}

.portal-user-text {
  display: flex;
  flex-direction: column;
  align-items: flex-end;
}
.portal-user-email {
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-weight: 400;
  color: var(--ink);
  max-width: 200px;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.portal-user-tenant {
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-weight: 400;
  color: var(--text-muted);
}
.portal-user-avatar {
  width: 32px;
  height: 32px;
  border-radius: 50%;
  background: var(--tint);
  color: var(--ink);
  display: flex;
  align-items: center;
  justify-content: center;
  flex-shrink: 0;
}

/* ── Left sidebar ── */
.sidebar {
  width: 300px;
  flex-shrink: 0;
  border-right: 1px solid var(--border);
  background: var(--surface);
  display: flex;
  flex-direction: column;
  overflow: hidden;
  transition:
    width var(--motion-collapse),
    opacity var(--motion-enter);
}
.sidebar--collapsed {
  width: 0;
  opacity: 0;
  border-right: none;
  overflow: hidden;
}
.chat-view--hidden .sidebar {
  transition: none;
}
.sidebar-scroll {
  flex: 1;
  overflow-y: auto;
  padding: 8px 0 12px;
  display: flex;
  flex-direction: column;
  gap: 2px;
}
.sidebar-category-label {
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 500;
  color: var(--text-muted);
  margin-bottom: 4px;
  padding: 0 16px;
}
.sidebar-category--border {
  margin-top: 12px;
  padding-top: 4px;
}
.sidebar-category-label--toggle {
  display: flex;
  align-items: center;
  justify-content: space-between;
  cursor: pointer;
  user-select: none;
  border-radius: var(--radius);
  padding: 6px 16px;
}
.sidebar-category-label--toggle:hover {
  background: var(--hover);
}
.sidebar-section-toggle {
  width: 100%;
  border: 0;
  background: transparent;
  font-family: inherit;
  text-align: left;
}
.sidebar-section-heading {
  display: flex;
  align-items: center;
  gap: 6px;
  padding-right: 12px;
}
.sidebar-section-heading .sidebar-section-toggle {
  flex: 1;
  min-width: 0;
}
.sidebar-section-action {
  flex: 0 0 auto;
  min-height: 32px;
  white-space: nowrap;
}
.collapse-chevron {
  width: 14px;
  height: 14px;
  transition: transform var(--motion-fast);
  flex-shrink: 0;
}
.collapse-chevron--collapsed {
  transform: rotate(-90deg);
}
.collapse-body {
  overflow: hidden;
  max-height: 2000px;
  opacity: 1;
  transition:
    max-height var(--motion-collapse),
    opacity var(--motion-enter);
}
.collapse-body--collapsed {
  max-height: 0;
  opacity: 0;
  transition:
    max-height var(--motion-collapse),
    opacity var(--motion-enter);
}
.sidebar-question {
  display: flex;
  align-items: center;
  width: calc(100% - 24px);
  min-height: 44px;
  margin: 1px 12px;
  padding: 10px 12px;
  border: 1px solid transparent;
  border-radius: var(--radius);
  background: transparent;
  font-size: var(--text-label-size);
  font-weight: 400;
  color: var(--text-muted);
  cursor: pointer;
  text-align: left;
  line-height: var(--text-label-line);
  transition:
    background var(--motion-fast),
    box-shadow var(--motion-fast),
    color var(--motion-fast);
  font-family: inherit;
}
.sidebar-question:hover:not(:disabled) {
  background: var(--hover);
  color: var(--ink);
  box-shadow: none;
}
.sidebar-question:disabled {
  opacity: 0.4;
  cursor: default;
}
.sidebar-question-label--score {
  font-weight: 500;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
}
.sidebar-question--score-cta {
  margin: 8px 12px 10px;
  padding: 8px 12px;
  background: transparent;
  border: 1px solid transparent;
  border-radius: var(--radius);
  text-align: center;
  color: var(--accent);
  width: calc(100% - 24px);
  font-weight: 500;
}
.sidebar-question--score-cta:hover {
  background: var(--accent-soft);
  color: var(--accent-hover);
  box-shadow: none;
}

/* ── Maturity levels (Crawl / Walk / Run): navigation rows with stars ── */
.maturity-card {
  display: flex;
  flex-direction: column;
  gap: 2px;
  margin: 1px 12px;
  padding: 8px 12px;
  border-radius: var(--radius);
  cursor: pointer;
  transition: background var(--motion-fast);
  user-select: none;
}
.maturity-card:hover:not(.maturity-card--disabled) {
  background: var(--hover);
}
.maturity-card:focus-visible,
.maturity-card-chevron:focus-visible {
  outline: 2px solid var(--accent);
  outline-offset: 2px;
}
.maturity-card--disabled {
  opacity: 0.55;
  cursor: default;
}
.maturity-card-header {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  gap: 8px;
}
.maturity-card-title {
  display: flex;
  flex-direction: column;
  gap: 2px;
  min-width: 0;
}
.maturity-card-label {
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 500;
  color: var(--ink);
}
.maturity-card-subtitle {
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-weight: 400;
  color: var(--text-muted);
}
.maturity-card-cta {
  flex-shrink: 0;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-weight: 500;
  color: var(--text-muted);
  white-space: nowrap;
}
.maturity-card:hover:not(.maturity-card--disabled) .maturity-card-cta {
  color: var(--ink);
}
.maturity-card-body {
  display: flex;
  align-items: baseline;
  justify-content: space-between;
  gap: 10px;
  margin-top: 2px;
}
.maturity-card-stars {
  display: inline-flex;
  align-items: center;
  gap: 2px;
  line-height: 1;
}
/* Not scored yet: a quiet caption instead of stars. */
.maturity-card-stars--empty {
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
}
.maturity-card-chevron {
  width: 16px;
  height: 16px;
  color: var(--text-muted);
  cursor: pointer;
  padding: 2px;
  border-radius: var(--radius);
  transition:
    transform var(--motion-fast),
    background var(--motion-fast),
    color var(--motion-fast);
}
.maturity-card-chevron:hover {
  background: var(--hover);
  color: var(--ink);
}

.sidebar-question--locked {
  opacity: 0.4;
}
.sidebar-question--locked:hover {
  background: transparent;
  color: var(--ink);
}

/* ── Category header layout ── */
.sidebar-category-label {
  display: flex;
  align-items: center;
  justify-content: space-between;
}
.sidebar-category-left {
  display: flex;
  flex-direction: column;
  gap: 1px;
}
.sidebar-category-subtitle {
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-weight: 400;
  color: var(--text-muted);
}
.sidebar-category-right {
  display: flex;
  align-items: center;
  gap: 6px;
}
.sidebar-stars {
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
}

/* ── Assessment summary rows ── */
.assessment-summary {
  padding: 8px 4px 4px;
  margin-top: 8px;
  background: transparent;
}
.assessment-row {
  display: flex;
  flex-direction: column;
  gap: 4px;
  padding: 8px 4px 10px;
}
.assessment-label {
  color: var(--ink);
  font-weight: 500;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
}
.assessment-stars {
  line-height: 1;
  padding: 2px 0;
}
.assessment-star-icons {
  display: inline-flex;
  align-items: center;
  gap: 2px;
}
.assessment-detail-text {
  display: block;
  width: 100%;
  padding: 0;
  border: 0;
  background: transparent;
  color: var(--text-muted);
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-family: inherit;
  text-align: left;
  cursor: pointer;
}
.assessment-detail-text span {
  display: -webkit-box;
  overflow: hidden;
  -webkit-box-orient: vertical;
  -webkit-line-clamp: 2;
}
.assessment-detail-text[aria-expanded="true"] span {
  display: block;
  overflow: visible;
  -webkit-line-clamp: unset;
}
.assessment-detail-text:hover {
  color: var(--ink);
}
.sidebar-source {
  display: flex;
  align-items: center;
  gap: 10px;
  padding: 5px 16px;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  color: var(--ink);
}
.sidebar-source-dot {
  width: 7px;
  height: 7px;
  border-radius: 50%;
  flex-shrink: 0;
  background: var(--success);
  box-shadow: 0 0 4px rgba(26, 127, 55, 0.4);
}
.sidebar-source-dot--azure {
  background: var(--accent);
  box-shadow: 0 0 4px rgba(0, 120, 212, 0.4);
}
.sidebar-source-divider {
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-weight: 500;
  color: var(--text-muted);
  padding: 6px 16px 2px;
}
.sidebar-sub {
  display: flex;
  flex-direction: column;
  padding: 8px 16px;
  gap: 2px;
  border-bottom: 1px solid var(--border);
}
.sidebar-sub:last-child {
  border-bottom: none;
}
.sidebar-sub-name {
  font-size: var(--text-label-size);
  font-weight: 500;
  color: var(--ink);
  line-height: var(--text-label-line);
  word-break: break-word;
}
.sidebar-sub-id {
  font-size: var(--text-caption-size);
  color: var(--text-muted);
  font-family: inherit;
  word-break: break-all;
  line-height: var(--text-caption-line);
}
.sidebar-sub-tenant {
  font-size: var(--text-caption-size);
  color: var(--text-muted);
  line-height: var(--text-caption-line);
  word-break: break-word;
}
.sidebar-footer {
  flex-shrink: 0;
  padding: 8px 12px 12px;
  display: flex;
  flex-direction: column;
  gap: 4px;
  border-top: 1px solid var(--border);
}

/* ── Azure connect / status (sidebar footer) ──
   Plain rows like the rest of the navigation: no filled boxes, 8px corners,
   a tint only on hover or while a row is open. */
.tenant-input-area {
  margin-bottom: 6px;
}
.tenant-picker-toggle {
  width: 100%;
  margin: 0 0 4px;
  padding: 4px 8px;
  border: 0;
  border-radius: var(--radius);
  background: transparent;
  color: var(--accent);
  font: inherit;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  cursor: pointer;
}
.tenant-picker-toggle:hover {
  background: var(--hover);
}
.tenant-input-label {
  display: block;
  margin-bottom: 4px;
  color: var(--ink);
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
}
.tenant-input-help {
  margin: 4px 2px 0;
  color: var(--text-muted);
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
}
.tenant-input {
  width: 100%;
  padding: 8px 12px;
  border-radius: var(--radius);
  border: 1px solid var(--border);
  font: inherit;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  color: var(--ink);
  background: var(--surface);
  outline: none;
  box-sizing: border-box;
  transition:
    border-color var(--motion-fast),
    box-shadow var(--motion-fast);
}
.tenant-input::placeholder {
  color: var(--text-muted);
}
.tenant-input:focus {
  border-color: var(--accent);
  box-shadow: 0 0 0 3px var(--accent-soft-strong);
}
.tenant-input--highlight {
  border-color: var(--accent);
  box-shadow: 0 0 0 3px var(--accent-soft-strong);
}
.tenant-input--invalid,
.tenant-input--invalid:focus {
  border-color: var(--danger);
  box-shadow: 0 0 0 3px var(--danger-soft);
}
.tenant-input-help--error {
  color: var(--danger);
}
.es-tenant-input-row {
  width: 100%;
  max-width: 360px;
}
.es-tenant-input {
  max-width: 360px;
  text-align: center;
}
.azure-connect-btn {
  display: flex;
  align-items: center;
  gap: 8px;
  width: 100%;
  padding: 8px 14px;
  border-radius: var(--radius);
  border: 1px solid var(--border);
  background: var(--surface);
  color: var(--ink);
  font: inherit;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 500;
  cursor: pointer;
  transition:
    background var(--motion-fast),
    color var(--motion-fast);
  justify-content: center;
}
.azure-connect-btn:hover {
  color: var(--ink);
  background: var(--hover);
}
.saved-tenants {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 6px;
  margin-bottom: 4px;
}
.saved-tenants-label {
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  color: var(--text-muted);
  margin-right: 2px;
}
.saved-tenant-btn {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  padding: 4px 12px;
  border-radius: var(--radius);
  border: 1px solid var(--border);
  background: var(--surface);
  color: var(--ink);
  font: inherit;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-weight: 400;
  cursor: pointer;
  transition: background var(--motion-fast);
}
.saved-tenant-btn:hover {
  background: var(--hover);
}
.azure-connect-hint {
  display: block;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  color: var(--text-muted);
  text-align: center;
  margin-top: 4px;
}
.azure-status {
  padding: 2px 0;
}
.azure-status-info {
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 8px 12px;
  border-radius: var(--radius);
}
.azure-status-text {
  flex: 1;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 400;
  color: var(--ink);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
.azure-disconnect-btn {
  background: none;
  border: none;
  color: var(--text-muted);
  cursor: pointer;
  padding: 2px;
  border-radius: var(--radius);
  display: flex;
  align-items: center;
}
.azure-disconnect-btn:hover {
  color: var(--danger);
}
.github-connection img {
  flex-shrink: 0;
}
/* Footer rows share one icon treatment: 16px, muted, before the label. */
.addons-heading > .app-icon:first-child {
  flex-shrink: 0;
  color: var(--text-muted);
}
/* Tenant rows reuse the scope rows; the current tenant carries the check mark. */
.tenant-row:disabled {
  cursor: default;
}
.tenant-row:disabled:hover {
  background: transparent;
}
.tenant-row-domain {
  flex-shrink: 0;
  align-self: center;
  margin: 0 12px 0 8px;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  color: var(--text-muted);
  white-space: nowrap;
}
/* ── Add-on scopes (delegated, incremental consent) ── */
.addons-section {
  display: flex;
  flex-direction: column;
  gap: 4px;
}
.addons-heading {
  display: flex;
  align-items: center;
  justify-content: flex-start;
  gap: 8px;
  padding: 8px 12px;
  margin-bottom: 2px;
  background: none;
  border: none;
  cursor: pointer;
  width: 100%;
  text-align: left;
  font: inherit;
  border-radius: var(--radius);
  transition: background var(--motion-fast);
}
.addons-heading:hover {
  background: var(--hover);
}
.addons-heading-text {
  display: flex;
  align-items: baseline;
  gap: 6px;
  min-width: 0;
  white-space: nowrap;
}
.addons-heading-chevron {
  flex-shrink: 0;
  color: var(--text-muted);
  margin-left: auto;
  transition: transform 0.4s cubic-bezier(0.4, 0, 0.2, 1);
}
.addons-heading-chevron.open {
  transform: rotate(180deg);
}
.addons-body-wrap {
  max-height: 0;
  overflow: hidden;
  opacity: 0;
  transition:
    max-height 0.6s cubic-bezier(0.4, 0, 0.2, 1),
    opacity 0.45s ease;
}
.addons-body-wrap.open {
  max-height: 1200px;
  opacity: 1;
}
.addons-body {
  display: flex;
  flex-direction: column;
  gap: 6px;
}
.addons-title {
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 400;
  color: var(--ink);
}
.addons-sub {
  font-size: var(--text-caption-size);
  color: var(--text-muted);
  line-height: var(--text-caption-line);
}
.addons-sub strong {
  color: var(--ink);
  font-weight: 500;
}
.addons-group {
  margin: 8px 0 2px;
  padding: 0 9px;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  color: var(--text-muted);
}
.scope-row {
  border-radius: var(--radius);
  transition: background var(--motion-fast);
  overflow: hidden;
}
.scope-row--open {
  background: var(--hover);
}
.scope-row--active {
  background: transparent;
}
/* Onboarding glow tour — pulses each row briefly so user sees it's expandable */
.scope-row--glow {
  animation: scope-glow 0.75s ease-in-out;
}
@keyframes scope-glow {
  0% {
    box-shadow: 0 0 0 0 rgba(0, 120, 212, 0);
  }
  40% {
    box-shadow: 0 0 0 4px rgba(0, 120, 212, 0.2);
  }
  100% {
    box-shadow: 0 0 0 0 rgba(0, 120, 212, 0);
  }
}
.scope-row-summary {
  display: flex;
  align-items: stretch;
  gap: 8px;
  padding: 0 0 0 9px;
  cursor: pointer;
  width: 100%;
  background: none;
  border: none;
  text-align: left;
  font: inherit;
  color: inherit;
  transition: background 0.15s;
  min-height: 36px;
}
.scope-row-summary:hover {
  background: var(--hover);
}
.scope-row--open .scope-row-summary:hover {
  background: transparent;
}
.scope-row-mark {
  flex-shrink: 0;
  align-self: center;
  width: 18px;
  height: 18px;
  border-radius: 50%;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  font-weight: 500;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  background: var(--selected);
  color: var(--text-muted);
}
.scope-row--active .scope-row-mark {
  background: var(--success);
  color: #fff;
}
.scope-row-title {
  font-size: var(--text-label-size);
  font-weight: 400;
  color: var(--ink);
  line-height: var(--text-label-line);
  flex: 1;
  min-width: 0;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
  align-self: center;
}
.scope-row-chevron {
  flex-shrink: 0;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 32px;
  align-self: stretch;
  color: var(--text-muted);
  transition: transform 0.4s cubic-bezier(0.4, 0, 0.2, 1);
  pointer-events: none;
}
.scope-row--open .scope-row-chevron {
  transform: rotate(180deg);
}
.scope-row-detail-wrap {
  max-height: 0;
  overflow: hidden;
  transition: max-height 0.5s cubic-bezier(0.4, 0, 0.2, 1);
}
.scope-row--open .scope-row-detail-wrap {
  max-height: 280px;
}
.scope-row-detail {
  padding: 4px 9px 9px 35px;
  display: flex;
  flex-direction: column;
  gap: 6px;
}
.scope-row-desc {
  font-size: var(--text-caption-size);
  color: var(--text-muted);
  line-height: var(--text-caption-line);
  margin: 0;
}
.scope-row-meta {
  display: flex;
  flex-wrap: wrap;
  gap: 4px;
}
.scope-badge {
  display: inline-flex;
  align-items: center;
  gap: 3px;
  padding: 1px 8px;
  border-radius: var(--radius);
  background: var(--selected);
  color: var(--text-muted);
  font-size: var(--text-caption-size);
  font-weight: 400;
  line-height: var(--text-caption-line);
}
.scope-badge--delegated {
  background: var(--accent-soft);
  color: var(--accent-hover);
}
/* Compact summary-only delegated chip — just the icon */
.scope-row-summary > .scope-badge--delegated {
  padding: 1px 4px;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
}
.scope-row-perms {
  font-family: inherit;
  font-size: var(--text-caption-size);
  color: var(--text-muted);
  line-height: var(--text-caption-line);
  word-break: break-word;
  margin: 0;
}
.scope-row-connect {
  align-self: flex-start;
  margin-top: 2px;
  padding: 4px 14px;
  border-radius: var(--radius);
  border: 1px solid var(--accent);
  background: var(--accent);
  color: #fff;
  font: inherit;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-weight: 500;
  cursor: pointer;
  transition: background var(--motion-fast);
}
.scope-row-connect:hover {
  background: var(--accent-hover);
  border-color: var(--accent-hover);
}
.scope-row-status {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-weight: 500;
  color: var(--success);
}
.scope-row-add {
  align-self: flex-start;
  margin-top: 4px;
  padding: 4px 14px;
  border-radius: var(--radius);
  border: 1px solid var(--accent);
  background: var(--accent);
  color: #fff;
  font: inherit;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-weight: 500;
  cursor: pointer;
  transition:
    background var(--motion-fast),
    border-color var(--motion-fast);
}
.scope-row-add:hover {
  background: var(--accent-hover);
  border-color: var(--accent-hover);
}
.addons-divider {
  height: 1px;
  background: var(--border);
  margin: 4px 0 2px;
}
.scope-grant-all {
  display: flex;
  align-items: flex-start;
  gap: 8px;
  padding: 8px 12px;
  border-radius: var(--radius);
  border: 1px solid var(--border);
  background: transparent;
  text-align: left;
  font: inherit;
  cursor: pointer;
  transition:
    background var(--motion-fast),
    border-color var(--motion-fast);
  width: 100%;
}
.scope-grant-all:hover {
  border-color: var(--text-muted);
  background: var(--hover);
}
.scope-grant-all-icon {
  flex-shrink: 0;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  margin-top: 1px;
}
.scope-grant-all-body {
  display: flex;
  flex-direction: column;
  gap: 2px;
  min-width: 0;
  flex: 1;
}
.scope-grant-all-title {
  font-size: var(--text-caption-size);
  font-weight: 500;
  color: var(--ink);
  line-height: var(--text-caption-line);
  display: inline-flex;
  align-items: center;
  gap: 6px;
  flex-wrap: wrap;
}
.scope-grant-all-tag {
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-weight: 500;
  padding: 1px 8px;
  border-radius: var(--radius);
  background: var(--warning-soft);
  color: #8a6914;
}
.scope-grant-all-desc {
  font-size: var(--text-caption-size);
  color: var(--text-muted);
  line-height: var(--text-caption-line);
}
.azure-revoke-btn {
  width: 100%;
  padding: 6px 8px;
  margin-top: 4px;
  border-radius: var(--radius);
  border: none;
  background: transparent;
  color: var(--text-muted);
  font: inherit;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  cursor: pointer;
  transition: color var(--motion-fast);
  text-decoration: underline;
  text-underline-offset: 2px;
}
.azure-revoke-btn:hover {
  color: var(--danger);
}

/* ── Chat main area ── */
.chat-main {
  flex: 1;
  display: flex;
  flex-direction: column;
  min-width: 0;
  min-height: 0;
  overflow: hidden;
  position: relative;
}

/* ── Drag-drop overlay ── */
.drop-overlay {
  position: absolute;
  inset: 0;
  z-index: 50;
  display: flex;
  align-items: center;
  justify-content: center;
  background: var(--backdrop);
  backdrop-filter: blur(4px);
  pointer-events: all;
}
.drop-overlay-card {
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: 0.75rem;
  padding: 2rem 3rem;
  border: 2px dashed rgba(255, 255, 255, 0.65);
  border-radius: var(--radius-lg);
  color: #fff;
  background: rgba(30, 41, 59, 0.85);
}
.drop-overlay-title {
  font-size: var(--text-title-size);
  line-height: var(--text-title-line);
  font-weight: 500;
}
.drop-overlay-sub {
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  opacity: 0.8;
}

/* ── Attachment chips ── */
.attachment-chips {
  display: flex;
  flex-wrap: wrap;
  gap: 0.4rem;
  padding: 0.5rem 0.75rem 0;
}
.attachment-chip {
  display: inline-flex;
  align-items: center;
  gap: 0.4rem;
  padding: 0.3rem 0.55rem;
  background: var(--tint);
  border: 1px solid var(--border);
  border-radius: var(--radius);
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  color: var(--ink);
  max-width: 280px;
}
.attachment-chip--up {
  opacity: 0.7;
}
.attachment-chip--err {
  border-color: transparent;
  color: var(--danger);
  background: var(--danger-soft);
}
.attachment-chip-thumb {
  width: 22px;
  height: 22px;
  border-radius: var(--radius);
  object-fit: cover;
  flex-shrink: 0;
  border: 1px solid var(--border);
}
.attachment-chip-name {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  max-width: 160px;
}
.attachment-chip-meta {
  opacity: 0.65;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
}
.attachment-chip-x {
  background: transparent;
  border: 0;
  cursor: pointer;
  font-size: var(--text-label-size);
  line-height: 1;
  padding: 0 0.15rem;
  color: inherit;
  opacity: 0.6;
}
.attachment-chip-x:hover {
  opacity: 1;
}

/* ── Inline Analyze CTA above input ── */
.attach-analyze-row {
  display: flex;
  align-items: center;
  justify-content: flex-start;
  gap: 0.6rem;
  padding: 0 0 0.25rem;
}
.attach-analyze-btn {
  align-self: flex-start;
  display: inline-flex;
  align-items: center;
  gap: 0.4rem;
  padding: 0.5rem 1rem;
  background: var(--accent);
  color: #fff;
  border: 0;
  border-radius: var(--radius);
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 500;
  cursor: pointer;
  box-shadow: 0 0 0 0 rgba(0, 120, 212, 0.5);
  animation: attach-analyze-glow 2.2s ease-in-out infinite;
  transition:
    background 0.15s,
    transform 0.05s;
}
.attach-analyze-btn:hover {
  background: var(--accent-hover);
}
.attach-analyze-btn:active {
  transform: translateY(1px);
}
.attach-analyze-btn:disabled {
  opacity: 0.5;
  cursor: not-allowed;
  animation: none;
  box-shadow: none;
}
@keyframes attach-analyze-glow {
  0%,
  100% {
    box-shadow: 0 0 0 0 rgba(0, 120, 212, 0.5);
  }
  50% {
    box-shadow: 0 0 0 8px rgba(0, 120, 212, 0);
  }
}

.messages {
  flex: 1;
  overflow-y: auto;
  min-height: 0;
  display: flex;
  flex-direction: column;
  /* No scroll-behavior:smooth here — scrolling behavior is controlled
     per-call in scrollToBottom/forceScrollToBottom (instant follow while
     streaming; smooth only for short deliberate hops). */
}
.messages-inner {
  padding: 24px 24px 16px;
  display: flex;
  flex-direction: column;
  gap: 16px;
  width: 100%;
  max-width: 960px;
  margin: 0 auto;
  min-width: 0;
  flex: 1;
}

/* Floating "jump to latest" pill — anchored to the bottom edge of the
   messages viewport via a zero-height wrapper, so it tracks the composer
   regardless of its height (autogrow textarea, attachment chips, cards). */
.jump-latest-anchor {
  position: relative;
  height: 0;
  z-index: 6;
}
.jump-latest {
  position: absolute;
  bottom: 14px;
  left: 50%;
  transform: translateX(-50%);
  display: inline-flex;
  align-items: center;
  white-space: nowrap;
  gap: 6px;
  padding: 6px 14px;
  border: 1px solid var(--border);
  border-radius: var(--radius);
  background: var(--surface);
  backdrop-filter: blur(8px);
  color: var(--ink);
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-weight: 500;
  font-family: inherit;
  cursor: pointer;
  box-shadow: var(--shadow);
  transition:
    background 0.15s ease,
    box-shadow 0.15s ease;
}
.jump-latest:hover {
  background: var(--surface);
  box-shadow: var(--shadow);
}

/* ── Empty state ── */
/* A container, so the start page lays out by the chat column's own width; its
   auto margins centre it vertically when the column is taller than it. */
.empty-state {
  container-type: inline-size;
  display: flex;
  flex-direction: column;
  align-items: center;
  padding: clamp(12px, 3.5vh, 40px) 0 0;
  max-width: 960px;
  margin: auto;
  width: 100%;
  animation: fadeSlideIn 0.35s ease;
}
@keyframes fadeSlideIn {
  from {
    opacity: 0;
    transform: translateY(8px);
  }
  to {
    opacity: 1;
    transform: translateY(0);
  }
}
.es-headline {
  font-size: var(--text-heading-size);
  line-height: var(--text-heading-line);
  font-weight: 500;
  margin: 0 0 0.4rem;
  color: var(--ink);
}
.es-tagline {
  font-size: var(--text-heading-size);
  line-height: var(--text-heading-line);
  color: var(--text-muted);
  margin: 0;
  text-align: center;
}

/* ===== Modern hero (empty-state landing) ===== */
.hero {
  width: 100%;
  max-width: 960px;
  margin: 0 auto;
  display: flex;
  flex-direction: column;
  align-items: center;
  text-align: center;
  padding: 0;
}
.hero-eyebrow {
  display: inline-flex;
  align-items: center;
  gap: 8px;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-weight: 500;
  color: var(--accent);
  background: var(--accent-soft);
  padding: 6px 14px;
  border-radius: var(--radius);
  margin-bottom: clamp(1rem, 2.5vh, 1.6rem);
}
.hero-eyebrow-dot {
  width: 6px;
  height: 6px;
  border-radius: 50%;
  background: var(--accent);
  box-shadow: 0 0 0 4px rgba(0, 120, 212, 0.18);
  animation: hero-pulse 2.4s ease-in-out infinite;
}
@keyframes hero-pulse {
  0%,
  100% {
    box-shadow: 0 0 0 4px rgba(0, 120, 212, 0.18);
  }
  50% {
    box-shadow: 0 0 0 8px rgba(0, 120, 212, 0.04);
  }
}
.hero-title {
  font-size: clamp(2rem, 4vw, 2.75rem);
  font-weight: 800;
  line-height: 1.05;
  letter-spacing: -0.035em;
  margin: 0 0 clamp(20px, 4vh, 36px);
  color: var(--ink);
}
.hero-title-accent {
  background: var(--brand-gradient);
  -webkit-background-clip: text;
  background-clip: text;
  -webkit-text-fill-color: transparent;
  color: transparent;
}
/* The products the agent's answers cover, under the title. */
.hero-products {
  margin: -8px 0 clamp(20px, 4vh, 32px);
  display: flex;
  flex-wrap: wrap;
  justify-content: center;
  align-items: center;
  font-size: var(--text-title-size);
  line-height: var(--text-title-line);
  color: var(--ink);
}
.hero-products-list {
  list-style: none;
  margin: 0;
  padding: 0;
  display: flex;
  flex-wrap: wrap;
  justify-content: center;
  gap: 10px 24px;
}
.hero-product {
  display: inline-flex;
  align-items: center;
  gap: 8px;
}
.hero-product img {
  display: block;
}
/* Start page: the maturity scores (signed in) above the most asked questions,
   each one click from an answer. */
.starters {
  width: 100%;
  display: flex;
  flex-direction: column;
  gap: 20px;
  text-align: left;
}
.starters-group {
  display: flex;
  flex-direction: column;
  gap: 12px;
  min-width: 0;
}
.starters-heading {
  margin: 0;
  font-size: var(--text-heading-size);
  line-height: var(--text-heading-line);
  font-weight: 600;
  color: var(--ink);
}
/* Starter cards follow Microsoft's Copilot prompt starter (Fluent AI
   PromptStarter, compact layout): a white card with a thin border, 12 px
   corners and regular body text that lifts under the pointer with Fluent's
   shadow16 and a 3% scale on its 200 ms decelerate curve. Nothing moves
   while idle. */
.starter-question {
  border: 1px solid var(--border);
  border-radius: var(--radius-lg);
  background: var(--surface);
  font: inherit;
  color: var(--ink);
  text-align: left;
  cursor: pointer;
  transition:
    transform var(--motion-lift),
    box-shadow var(--motion-lift);
}
.starter-question:hover:not(:disabled) {
  box-shadow: var(--shadow-raised);
  transform: scale(1.03);
}
.starter-question:active:not(:disabled) {
  box-shadow: var(--shadow-pressed);
}
@media (prefers-reduced-motion: reduce) {
  .starter-question:hover:not(:disabled) {
    transform: none;
  }
}
.starter-question:disabled {
  opacity: 0.45;
  cursor: default;
}
.starter-columns {
  display: grid;
  grid-template-columns: repeat(3, 1fr);
  gap: 20px;
}
/* Signed in, every product's spend is a fourth section, one column of four. */
.starter-columns--four {
  grid-template-columns: repeat(4, minmax(0, 1fr));
  column-gap: 16px;
}
.starter-question {
  display: flex;
  flex-direction: column;
  align-items: stretch;
  gap: 6px;
  width: 100%;
  padding: 10px 14px;
  font-size: var(--text-body-size);
  line-height: var(--text-body-line);
  font-weight: 400;
}
.starter-question-label {
  min-width: 0;
}
/* A section's heading with its badge beside it, or under it when the column is
   too narrow for both; the lines pack at the top, so headings with and without
   a badge line up. */
.starters-heading-row {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  align-content: flex-start;
  gap: 4px 8px;
  min-width: 0;
}
.access-hint {
  flex-basis: 100%;
  color: var(--text-muted);
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
}
.sidebar-question:has(.access-hint) { flex-wrap: wrap; }
.access-notice, .assessment-incomplete {
  padding: 10px 12px;
  border: 1px solid var(--warning-border);
  border-radius: var(--radius);
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  color: var(--ink);
}
.assessment-incomplete { margin-top: 10px; }
.access-notice {
  width: min(760px, calc(100% - 24px));
  margin: 8px auto 0;
  max-height: 40dvh;
  overflow-y: auto;
}
.access-notice--error { border-color: var(--danger-border); }
.access-actions, .consent-actions {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 6px;
}
.access-actions { margin-top: 8px; }
.consent-actions { justify-content: center; }
.consent-actions span { flex-basis: 100%; }
.access-actions .follow-up-btn { margin: 0; }
/* Marks a section whose questions are about a feature in preview. */
.starter-badge {
  display: inline-block;
  padding: 0 6px;
  border-radius: var(--radius);
  background: var(--preview-soft);
  color: var(--preview);
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-weight: 600;
  white-space: nowrap;
}
/* More/Fewer: a quiet text button under a section's cards, on phones only. */
.starter-more {
  align-self: flex-start;
  display: inline-flex;
  align-items: center;
  gap: 4px;
  padding: 4px 8px;
  border: none;
  border-radius: var(--radius);
  background: none;
  font: inherit;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 500;
  color: var(--accent);
  cursor: pointer;
  transition: background var(--motion-fast);
}
.starter-more:hover {
  background: var(--hover);
}
.starter-more-chevron {
  transition: transform var(--motion-fast);
}
.starter-more-chevron--up {
  transform: rotate(180deg);
}
@media (min-width: 721px) {
  .starter-more {
    display: none;
  }
}
@media (max-width: 720px) {
  .starter-columns {
    grid-template-columns: 1fr;
  }
  .starter-question--wide {
    display: none;
  }
}
/* Four columns need about 900 px of the chat column: below that the four
   sections sit two by two. */
@container (max-width: 899px) {
  .starter-columns--four {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
}
/* Side by side, the four sections share their rows, so the headings line up
   and so does each row of cards, whichever of them wraps. */
@container (min-width: 560px) {
  .starter-columns--four .starters-group {
    display: grid;
    grid-row: span 6;
    grid-template-rows: subgrid;
    row-gap: 12px;
  }
}
@container (min-width: 560px) and (max-width: 760px) {
  .starter-columns { grid-template-columns: repeat(2, minmax(0, 1fr)); }
  .starter-question { padding: 8px 12px; }
  .starters-group { gap: 8px; }
  .hero-title { margin-bottom: 20px; }
  .hero-products { margin-bottom: 16px; }
}
@container (max-width: 559px) {
  .starter-columns {
    grid-template-columns: minmax(0, 560px);
    justify-content: center;
  }
  .hero-title {
    font-size: var(--text-heading-size);
    line-height: var(--text-heading-line);
    margin-bottom: 10px;
  }
  .hero-products {
    margin: 0 0 14px;
    font-size: var(--text-label-size);
    line-height: var(--text-label-line);
  }
  .hero-products-list { gap: 4px 12px; }
  .hero-product { gap: 4px; }
  .starters-heading {
    font-size: var(--text-title-size);
    line-height: var(--text-title-line);
  }
  .starters-group { gap: 8px; }
  .starter-question { padding: 8px 12px; }
}
.es-eyebrow {
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-weight: 500;
  color: var(--accent);
  margin: 0 0 0.6rem;
  text-align: center;
}
.es-sub {
  font-size: var(--text-label-size);
  color: var(--text-muted);
  margin: 0 0 1rem;
  line-height: var(--text-label-line);
  text-align: center;
  max-width: 480px;
}
.es-connect-bar {
  margin-bottom: 1rem;
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: 8px;
}
.es-connect-bar .es-step-btn {
  display: inline-flex;
  align-items: center;
  gap: 8px;
  padding: 8px 20px;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  border-radius: var(--radius);
  border: none;
  font-weight: 500;
  cursor: pointer;
}
.es-capabilities {
  width: 100%;
  margin-bottom: 1.25rem;
}
.es-capabilities-grid {
  display: grid;
  grid-template-columns: repeat(2, 1fr);
  gap: 2px;
}
.es-cap-item {
  padding: 12px 16px;
}
.es-cap-title {
  font-size: var(--text-label-size);
  font-weight: 500;
  color: var(--ink);
  line-height: var(--text-label-line);
  margin-bottom: 3px;
}
.es-cap-desc {
  font-size: var(--text-caption-size);
  color: var(--text-muted);
  line-height: var(--text-caption-line);
}

/* ── Quick grid cards ── */
.es-quick-grid {
  display: grid;
  grid-template-columns: repeat(3, 1fr);
  gap: 8px;
  width: 100%;
}
.es-quick-card {
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 10px 12px;
  border: 1px solid var(--border);
  border-radius: var(--radius);
  background: var(--surface);
  cursor: pointer;
  font: inherit;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  color: var(--ink);
  text-align: left;
  opacity: 0;
  animation: staggerSlideIn 0.5s ease forwards;
  transition:
    border-color var(--motion-fast),
    background var(--motion-fast);
}
.es-quick-card:nth-child(1) {
  animation-delay: 0.5s;
}
.es-quick-card:nth-child(2) {
  animation-delay: 0.6s;
}
.es-quick-card:nth-child(3) {
  animation-delay: 0.7s;
}
.es-quick-card:nth-child(4) {
  animation-delay: 0.5s;
}
.es-quick-card:nth-child(5) {
  animation-delay: 0.6s;
}
.es-quick-card:nth-child(6) {
  animation-delay: 0.7s;
}
.es-quick-card:nth-child(7) {
  animation-delay: 0.5s;
}
.es-quick-card:nth-child(8) {
  animation-delay: 0.6s;
}
.es-quick-card:nth-child(9) {
  animation-delay: 0.7s;
}
.es-quick-card:hover {
  border-color: transparent;
  background: var(--hover);
}
.es-quick-icon {
  width: 28px;
  height: 28px;
  border-radius: var(--radius);
  background: var(--accent-soft);
  color: var(--accent);
  display: flex;
  align-items: center;
  justify-content: center;
  flex-shrink: 0;
}
.es-quick-icon--teal {
  background: var(--accent-soft);
  color: #008575;
}
.es-quick-icon--orange {
  background: var(--accent-soft);
  color: #d83b01;
}
.es-quick-icon--purple {
  background: var(--accent-soft);
  color: #8661c5;
}
.es-quick-icon--green {
  background: var(--accent-soft);
  color: var(--success);
}
.es-quick-icon--pink {
  background: var(--accent-soft);
  color: #b4009e;
}
.es-quick-icon--blue {
  background: var(--accent-soft);
  color: var(--accent);
}
.es-quick-icon--indigo {
  background: var(--accent-soft);
  color: #4f6bed;
}
.es-quick-icon--navy {
  background: var(--accent-soft);
  color: #002050;
}
.es-quick-label {
  font-weight: 500;
  line-height: var(--text-label-line);
}

/* ── Onboarding / Steps ── */
.es-onboarding {
  width: 100%;
  max-width: 760px;
  margin: 0 0 1.25rem;
  padding: 1rem;
  border: 1px solid var(--border);
  border-radius: var(--radius);
  background: var(--surface);
  box-shadow: none;
}
.es-steps {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 12px;
}
.es-step {
  display: flex;
  gap: 12px;
  align-items: flex-start;
  padding: 0.95rem;
  border: 1px solid var(--border);
  border-radius: var(--radius);
  background: var(--surface);
}
.es-step--active {
  border-color: var(--accent);
}
.es-step--done {
  border-color: transparent;
  background: var(--success-soft);
}
.es-step--blocked {
  opacity: 0.72;
}
.es-step-badge {
  width: 30px;
  height: 30px;
  border-radius: 50%;
  flex-shrink: 0;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  background: var(--accent-soft);
  color: var(--accent);
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 500;
}
.es-step--done .es-step-badge {
  background: var(--success-soft);
  color: var(--success);
}
.es-step-body {
  min-width: 0;
}
.es-step-title-row {
  display: flex;
  flex-wrap: wrap;
  gap: 6px 10px;
  align-items: center;
  margin-bottom: 0.25rem;
}
.es-step-title {
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 500;
  color: var(--ink);
}
.es-step-state {
  padding: 2px 8px;
  border-radius: var(--radius);
  background: var(--success-soft);
  color: var(--success);
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-weight: 500;
}
.es-step-state--pending {
  background: var(--accent-soft);
  color: var(--accent);
}
.es-step-state--blocked {
  background: var(--selected);
  color: var(--text-muted);
}
.es-step-copy {
  margin: 0 0 0.75rem;
  color: var(--text-muted);
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
}
.es-step-btn {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  min-height: 34px;
  padding: 6px 16px;
  border: 1px solid transparent;
  border-radius: var(--radius);
  font: inherit;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 500;
  cursor: pointer;
  transition:
    background var(--motion-fast),
    color var(--motion-fast);
}
.es-step-btn:disabled {
  opacity: 0.7;
  cursor: wait;
}
.es-step-btn--github {
  background: var(--ink);
  color: #fff;
}
.es-step-btn--github:hover {
  background: #2b2b2b;
}
.es-step-btn--azure {
  background: var(--accent);
  color: #fff;
  width: 100%;
  max-width: 360px;
}
.es-step-btn--azure:hover {
  background: var(--accent-hover);
}

/* ── Feature cards ── */
.es-features {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: 10px;
  width: 100%;
  margin-bottom: 1rem;
}
.es-feature {
  display: flex;
  gap: 10px;
  padding: 12px 14px;
  border: 1px solid var(--border);
  border-radius: var(--radius);
  background: var(--surface);
  transition: border-color var(--motion-fast);
}
.es-feature:hover {
  border-color: var(--accent);
}
.es-feature-icon {
  flex-shrink: 0;
  width: 34px;
  height: 34px;
  border-radius: var(--radius);
  background: var(--accent);
  color: #fff;
  display: flex;
  align-items: center;
  justify-content: center;
}
.es-feature-icon--safe {
  background: var(--success);
}
.es-feature-text {
  display: flex;
  flex-direction: column;
  gap: 2px;
  min-width: 0;
}
.es-feature-text strong {
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 500;
  color: var(--ink);
}
.es-feature-text span {
  font-size: var(--text-caption-size);
  color: var(--text-muted);
  line-height: var(--text-caption-line);
}

/* ── API pills ── */
.es-api-pills {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
  justify-content: center;
  margin-bottom: 1rem;
}
.es-api-pill {
  padding: 3px 10px;
  border-radius: var(--radius);
  border: 1px solid transparent;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  color: var(--text-muted);
  background: var(--hover);
}

/* ── Comparison table ── */
.es-compare {
  width: 100%;
  margin-bottom: 1rem;
  border: 1px solid var(--border);
  border-radius: var(--radius);
  overflow: hidden;
}
.es-compare-table {
  width: 100%;
  border-collapse: collapse;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
}
.es-compare-table th {
  background: var(--hover);
  font-weight: 500;
  text-align: left;
  padding: 8px 10px;
  color: var(--ink);
  border-bottom: 1px solid var(--border);
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
}
.es-compare-table th.es-compare-us {
  color: var(--accent);
}
.es-compare-table td {
  padding: 6px 10px;
  border-bottom: 1px solid var(--border);
  color: var(--text-muted);
}
.es-compare-table td:first-child {
  font-weight: 500;
  color: var(--ink);
  min-width: 120px;
}
.es-compare-table td.es-compare-us {
  color: var(--ink);
}
.es-compare-table tr:last-child td {
  border-bottom: none;
}
.es-compare-table tr:hover td {
  background: var(--hover);
}

/* ── Prompt pills ── */
.es-prompts {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
  justify-content: center;
  margin-bottom: 1rem;
}
.es-prompt {
  padding: 6px 14px;
  border: 1px solid var(--border);
  border-radius: var(--radius);
  background: transparent;
  color: var(--ink);
  font: inherit;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  cursor: pointer;
  transition:
    background var(--motion-fast),
    color var(--motion-fast);
}
.es-prompt:hover {
  background: var(--hover);
  color: var(--accent);
}

/* ── Messages ── */
.message-row {
  display: flex;
  width: 100%;
  min-width: 0;
  max-width: 960px;
  margin: 0 auto;
  animation: messageSlideIn var(--motion-enter);
}
@keyframes messageSlideIn {
  from {
    opacity: 0;
    transform: translateY(8px);
  }
  to {
    opacity: 1;
    transform: translateY(0);
  }
}
.message-row--user {
  flex-direction: column;
  align-items: flex-end;
}
/* Edit under the latest question: a quiet text button. */
.question-edit {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  margin-top: 4px;
  padding: 2px 8px;
  border: none;
  border-radius: var(--radius);
  background: transparent;
  font: inherit;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  color: var(--text-muted);
  cursor: pointer;
  transition:
    background var(--motion-fast),
    color var(--motion-fast);
}
.question-edit:hover:not(:disabled) {
  background: var(--hover);
  color: var(--ink);
}
.question-edit:disabled {
  opacity: 0.5;
  cursor: default;
}
.message-row--ai {
  justify-content: flex-start;
}
.message-row--system {
  justify-content: center;
}
.system-notice {
  max-width: 100%;
  margin: 2px 0;
  padding: 8px 16px;
  border-radius: var(--radius);
  background: var(--tint);
  border: 1px solid var(--border);
  color: var(--text-muted);
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  text-align: center;
}
.session-notice--activity {
  width: 100%;
  min-width: 0;
}
.change-review {
  width: 100%;
  min-width: 0;
  border: 1px solid var(--border);
  border-radius: var(--radius);
  background: var(--surface);
  padding: 12px 16px;
  color: var(--ink);
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
}
.change-review summary {
  cursor: pointer;
  font-weight: 500;
}
/* What the change does in plain words, derived from the exact request below. */
.change-review .change-review-summary {
  margin: 12px 0 0;
  font-weight: 600;
  overflow-wrap: anywhere;
}
.change-review-target {
  margin: 12px 0;
  overflow-wrap: anywhere;
  color: var(--text-muted);
}
.change-review pre {
  max-height: 240px;
  overflow: auto;
  white-space: pre-wrap;
  overflow-wrap: anywhere;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
}
.change-review p {
  margin: 10px 0;
  line-height: var(--text-label-line);
}
.change-review label {
  display: flex;
  align-items: flex-start;
  gap: 8px;
  line-height: var(--text-label-line);
}
.change-review label input {
  margin-top: 5px;
  accent-color: var(--accent);
}
.change-review-actions {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  margin-top: 12px;
}
.change-review button:disabled {
  opacity: 0.55;
  cursor: not-allowed;
}
.bubble--user {
  max-width: min(82%, 692px);
  border-radius: var(--radius-lg);
  padding: 12px 16px;
  background: var(--tint);
  color: var(--ink);
  font-size: var(--text-body-size);
  line-height: var(--text-body-line);
  word-wrap: break-word;
}
.ai-row {
  display: flex;
  flex-direction: column;
  gap: 8px;
  max-width: 100%;
  width: 100%;
  min-width: 0;
}
.ai-content {
  min-width: 0;
  max-width: 100%;
  overflow-x: auto;
}
.message-text {
  font-size: var(--text-body-size);
  line-height: var(--text-body-line);
  word-wrap: break-word;
  color: var(--ink);
}
/* Model-marked clickable prompt suggestions — [label](prompt:...) links. */
:deep(.prompt-chip) {
  display: inline-block;
  margin: 2px 4px 2px 0;
  padding: 5px 12px;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 500;
  font-family: inherit;
  color: var(--accent);
  background: var(--accent-soft);
  border: 1px solid transparent;
  border-radius: var(--radius);
  cursor: pointer;
  transition:
    background var(--motion-fast),
    transform 0.1s ease;
}
:deep(.prompt-chip:hover) {
  background: var(--accent-soft-strong);
  border-color: transparent;
  transform: translateY(-1px);
}
:deep(.prompt-chip:active) {
  transform: translateY(0);
}
/* Next-step chips that end an answer: one row of buttons below it, styled like
   the follow-up buttons. */
:deep(.prompt-chip-row) {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  margin-top: 12px;
}
:deep(.prompt-chip-row .prompt-chip) {
  margin: 0;
  background: var(--surface);
  color: var(--ink);
  border: 1px solid var(--border);
  border-radius: var(--radius);
  padding: 8px 14px;
  font-weight: 400;
  text-align: left;
  box-shadow: none;
}
:deep(.prompt-chip-row .prompt-chip:hover) {
  background: var(--hover);
  border-color: var(--border);
  box-shadow: none;
}
/* The turn's reasoning summary, shown above its answer while streaming and
   after it completes. Collapsible, but open by default. */
.thinking {
  display: flex;
  flex-direction: column;
  align-items: flex-start;
  gap: 4px;
  min-width: 0;
}
.reasoning-toggle {
  flex-shrink: 0;
  display: inline-flex;
  align-items: center;
  gap: 6px;
  margin-left: -8px;
  padding: 2px 8px;
  border: 0;
  border-radius: var(--radius);
  background: transparent;
  color: var(--text-muted);
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 500;
  cursor: pointer;
}
.reasoning-toggle:hover {
  background: var(--hover);
  color: var(--ink);
}
.reasoning-toggle:focus-visible {
  outline: 2px solid var(--accent);
  outline-offset: 1px;
}
.reasoning-chevron {
  transition: transform var(--motion-fast);
}
.reasoning-toggle[aria-expanded="false"] .reasoning-chevron {
  transform: rotate(-90deg);
}
.reasoning-panel {
  align-self: stretch;
  margin: 0 0 6px 1px;
  padding: 0 0 0 14px;
  border-left: 2px solid var(--border);
  color: var(--text-muted);
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  word-break: break-word;
  animation: reasoning-in var(--motion-enter);
  transform-origin: top;
}
.reasoning-panel--done {
  animation: none;
}
.reasoning-collapse-enter-active,
.reasoning-collapse-leave-active {
  overflow: hidden;
  transition:
    opacity var(--motion-collapse),
    max-height var(--motion-collapse),
    transform var(--motion-collapse);
}
.reasoning-collapse-enter-from,
.reasoning-collapse-leave-to {
  max-height: 0;
  opacity: 0;
  transform: translateY(-4px);
}
.reasoning-collapse-enter-to,
.reasoning-collapse-leave-from {
  max-height: 720px;
  opacity: 1;
  transform: translateY(0);
}
@keyframes reasoning-in {
  from {
    opacity: 0;
    transform: translateY(-4px);
  }
}
@media (prefers-reduced-motion: reduce) {
  .reasoning-chevron,
  .reasoning-panel,
  .reasoning-collapse-enter-active,
  .reasoning-collapse-leave-active {
    transition: none;
    animation: none;
  }
}
/* Markdown inside the thinking panel. The reasoning stream is rendered through
   the same (HTML-escaping) Markdown renderer as the main answer, but the answer
   styles are scoped to .message-text, so these compact overrides keep headings,
   lists, code and tables from blowing up the small rolling window. */
.reasoning-md :deep(h2),
.reasoning-md :deep(h3),
.reasoning-md :deep(h4) {
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 500;
  margin: 6px 0 2px;
  color: var(--ink);
}
.reasoning-md :deep(strong) {
  font-weight: 500;
  color: var(--ink);
}
.reasoning-md :deep(p) {
  margin: 0 0 6px;
}
.reasoning-md :deep(p:last-child) {
  margin-bottom: 0;
}
.reasoning-md :deep(ol),
.reasoning-md :deep(ul) {
  margin: 2px 0;
  padding-left: 18px;
}
.reasoning-md :deep(li) {
  margin: 1px 0;
}
.reasoning-md :deep(code) {
  font-style: normal;
  font-family: inherit;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  background: var(--tint);
  padding: 0 4px;
  border-radius: var(--radius);
}
.reasoning-md :deep(pre) {
  font-style: normal;
  background: var(--tint);
  border: 1px solid transparent;
  border-radius: var(--radius);
  padding: 6px 8px;
  margin: 4px 0;
  overflow-x: auto;
  white-space: pre;
}
.reasoning-md :deep(pre code) {
  background: none;
  padding: 0;
}
/* A stray table in reasoning shouldn't dominate the panel — render it compact. */
.reasoning-md :deep(table) {
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  border-collapse: collapse;
}
.reasoning-md :deep(.prompt-chip) {
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  padding: 3px 9px;
}

/* ── Message content styling ── */
.message-text :deep(pre) {
  background: var(--hover);
  border: 1px solid transparent;
  border-radius: var(--radius);
  padding: 12px 16px;
  margin: 8px 0;
  overflow-x: auto;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
}
.message-text :deep(code) {
  background: var(--tint);
  padding: 2px 6px;
  border-radius: var(--radius);
  font-size: inherit;
  font-family: inherit;
}
.message-text :deep(pre code) {
  background: none;
  padding: 0;
}
/* Tables fit the column where they can: headers wrap, figures and identifiers
   stay whole. A wider table keeps its first column pinned while it scrolls, and
   edge shadows (local backgrounds over scroll shadows) show there is more. */
.message-text :deep(.wt-wrap) {
  margin: 12px 0 16px;
  border-radius: var(--radius);
  border: 1px solid var(--border);
  overflow-x: auto;
  background:
    linear-gradient(to right, #fff 30%, rgba(255, 255, 255, 0)) left center /
      32px 100% no-repeat local,
    linear-gradient(to left, #fff 30%, rgba(255, 255, 255, 0)) right center /
      32px 100% no-repeat local,
    radial-gradient(farthest-side at 0 50%, rgba(0, 0, 0, 0.14), transparent)
      left center / 12px 100% no-repeat scroll,
    radial-gradient(farthest-side at 100% 50%, rgba(0, 0, 0, 0.14), transparent)
      right center / 12px 100% no-repeat scroll,
    #fff;
}
.message-text :deep(.wow-table) {
  border-collapse: separate;
  border-spacing: 0;
  width: 100%;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  color: var(--ink);
  background: transparent;
}
.message-text :deep(.wow-table th) {
  text-align: left;
  padding: 10px 14px;
  color: var(--text-muted);
  font-weight: 500;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  border-bottom: 1px solid var(--border);
  background: var(--tint);
  min-width: 4.5rem;
  vertical-align: bottom;
}
.message-text :deep(.wow-table td) {
  padding: 10px 14px;
  border: none;
  border-bottom: 1px solid var(--border);
  color: var(--ink);
  vertical-align: top;
}
.message-text :deep(.wow-table th:first-child),
.message-text :deep(.wow-table td:first-child) {
  position: sticky;
  left: 0;
  z-index: 1;
  min-width: 7rem;
  max-width: 16rem;
}
.message-text :deep(.wow-table td:first-child) {
  background: var(--surface);
  font-weight: 500;
}
.message-text :deep(.wow-table code.wt-id) {
  white-space: nowrap;
}
.message-text :deep(.wow-table td a),
.message-text :deep(.wow-table td code:not(.wt-id)) {
  overflow-wrap: anywhere;
}
.message-text :deep(.wow-table tbody tr:last-child td) {
  border-bottom: none;
}
.message-text :deep(.wow-table tbody tr td) {
  transition: background 0.18s ease;
}
.message-text :deep(.wow-table tbody tr:hover td) {
  background: var(--hover);
}
.message-text :deep(.wow-table .wt-num) {
  text-align: right;
  font-family: inherit;
  font-variant-numeric: tabular-nums;
  color: var(--ink);
}
.message-text :deep(.wow-table td.wt-num) {
  white-space: nowrap;
}
.message-text :deep(.wow-table .wt-up) {
  color: var(--success);
  font-weight: 500;
}
.message-text :deep(.wow-table .wt-down) {
  color: #d83b01;
  font-weight: 500;
}
.message-text :deep(.wow-table .wt-flat) {
  color: var(--text-muted);
  font-weight: 500;
}
.message-text :deep(.wow-table .wt-tag) {
  display: inline-block;
  padding: 3px 9px;
  border-radius: var(--radius);
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-weight: 500;
}
.message-text :deep(.wow-table .wt-tag-g) {
  background: var(--success-soft);
  color: var(--success);
}
.message-text :deep(.wow-table .wt-tag-w) {
  background: var(--warning-soft);
  color: #b08000;
}
.message-text :deep(.wow-table .wt-tag-b) {
  background: var(--danger-soft);
  color: #d83b01;
}
.message-text :deep(.wow-table .wt-bar) {
  display: inline-block;
  position: relative;
  width: 56px;
  height: 4px;
  margin-left: 10px;
  border-radius: 4px;
  background: var(--tint);
  vertical-align: middle;
  overflow: hidden;
}
.message-text :deep(.wow-table .wt-bar > i) {
  position: absolute;
  left: 0;
  top: 0;
  bottom: 0;
  background: var(--accent);
  border-radius: 4px;
  animation: wt-bar-grow 1s cubic-bezier(0.2, 0.8, 0.2, 1) both;
}
@keyframes wt-bar-grow {
  from {
    width: 0 !important;
  }
}

.message-text :deep(table:not(.wow-table)) {
  border-collapse: collapse;
  width: 100%;
  margin: 8px 0;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  display: block;
  overflow-x: auto;
}
.message-text :deep(table:not(.wow-table) th),
.message-text :deep(table:not(.wow-table) td) {
  border: 1px solid var(--border);
  padding: 6px 10px;
  text-align: left;
}
.message-text :deep(table:not(.wow-table) th) {
  background: var(--tint);
  font-weight: 500;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
}
.message-text :deep(table:not(.wow-table) tr:nth-child(even)) {
  background: var(--tint);
}
.message-text :deep(h2),
.message-text :deep(h3),
.message-text :deep(h4) {
  margin: 20px 0 8px;
  font-weight: 600;
  color: var(--ink);
}
.message-text :deep(h2) {
  font-size: var(--text-heading-size);
  line-height: var(--text-heading-line);
}
.message-text :deep(h3) {
  font-size: var(--text-title-size);
  line-height: var(--text-title-line);
}
.message-text :deep(h4) {
  font-size: var(--text-body-size);
  line-height: var(--text-body-line);
}
.message-text :deep(p) {
  margin: 0 0 12px;
}
.message-text > :deep(:last-child),
.message-text :deep(li > p:last-child) {
  margin-bottom: 0;
}
.message-text > :deep(:first-child) {
  margin-top: 0;
}
.message-text :deep(ol),
.message-text :deep(ul) {
  margin: 4px 0 12px;
  padding-left: 1.5rem;
}
.message-text :deep(li) {
  margin: 4px 0;
}
.message-text :deep(li > ol),
.message-text :deep(li > ul) {
  margin: 4px 0;
}
.message-text :deep(li::marker) {
  color: var(--text-muted);
}
.message-text :deep(.md-task) {
  display: inline-block;
  width: 14px;
  height: 14px;
  margin: 0 8px -2px -20px;
  border: 1.5px solid var(--text-muted);
  border-radius: var(--radius);
  vertical-align: baseline;
}
.message-text :deep(li:has(> .md-task)) {
  list-style: none;
}
.message-text :deep(.md-task--done) {
  background: var(--accent);
  border-color: var(--accent);
}
.message-text :deep(blockquote) {
  margin: 8px 0 12px;
  padding: 2px 0 2px 14px;
  border-left: 3px solid var(--border);
  color: var(--text-muted);
}
.message-text :deep(hr) {
  margin: 16px 0;
  border: 0;
  border-top: 1px solid var(--border);
}
.message-text :deep(a) {
  color: var(--accent);
  text-decoration: underline;
  text-decoration-color: rgba(0, 120, 212, 0.35);
  text-underline-offset: 2px;
}
.message-text :deep(a:hover) {
  text-decoration-color: currentColor;
}
.message-text :deep(strong) {
  font-weight: 600;
}
.message-text :deep(del) {
  color: var(--text-muted);
}
.message-text :deep(.wow-table .wt-c) {
  text-align: center;
}
.message-text :deep(.wow-table .wt-r) {
  text-align: right;
}

/* ── Charts ── */
.chart-container {
  width: 100%;
  height: 340px;
  margin: 0 0 12px;
  border-radius: var(--radius);
  background: var(--surface);
  border: 1px solid var(--border);
  overflow: hidden;
  padding: 12px;
  transition:
    box-shadow 0.25s ease,
    transform 0.25s ease;
}
.chart-container:hover {
}

/* ── Input area ── */
.file-index, .pricing-intake {
  max-height: 32dvh;
  overflow-y: auto;
  padding: 8px 12px;
  border: 1px solid var(--border);
  border-radius: var(--radius);
  color: var(--ink);
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
}
.file-index summary { cursor: pointer; }
.file-index button { display: block; text-align: left; overflow-wrap: anywhere; }
.pricing-intake p { margin: 4px 0; }
.input-area {
  flex-shrink: 0;
  padding: 12px 24px;
  max-width: 960px;
  margin: 0 auto;
  width: 100%;
  padding-bottom: max(12px, env(safe-area-inset-bottom));
  display: flex;
  flex-direction: column;
  align-items: stretch;
  gap: 6px;
}
/* The AI notice under the composer (Microsoft's AI Notice pattern). */
.input-notice {
  margin: 0;
  text-align: center;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  color: var(--text-muted);
}
.input-notice-link {
  padding: 0;
  border: none;
  background: none;
  font: inherit;
  color: var(--accent);
  text-decoration: underline;
  text-underline-offset: 2px;
  cursor: pointer;
}
.input-notice-link:hover {
  color: var(--accent-hover);
}
/* ── Job conversation context bar (above the composer) ── */
.job-context-bar {
  display: flex;
  align-items: center;
  gap: 10px;
  flex-wrap: wrap;
  padding: 6px 10px;
  border: 1px solid var(--border);
  border-radius: var(--radius);
  background: var(--tint);
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
}
.job-context-label {
  font-weight: 500;
  color: var(--ink);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
  max-width: 40%;
}
.job-context-actions {
  display: inline-flex;
  gap: 6px;
}
.job-context-btn {
  font: inherit;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  padding: 3px 10px;
  border: 1px solid var(--border);
  border-radius: var(--radius);
  background: var(--surface);
  color: var(--ink);
  cursor: pointer;
  display: inline-flex;
  align-items: center;
  gap: 6px;
  transition:
    border-color 0.12s ease,
    color 0.12s ease;
}
.job-context-btn:hover {
  border-color: var(--accent);
  color: var(--accent);
}
.job-context-btn:disabled {
  opacity: 0.5;
  cursor: default;
}
.job-context-hint {
  margin-left: auto;
  color: var(--text-muted);
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-style: italic;
}
.input-wrapper {
  display: flex;
  flex-direction: column;
  border: 1px solid var(--border);
  border-radius: var(--radius-lg);
  padding: 14px 18px 10px 20px;
  background: var(--surface);
  transition:
    border-color var(--motion-fast),
    box-shadow var(--motion-fast);
  flex: 1;
  min-width: 0;
}
.input-wrapper:focus-within {
  border-color: var(--accent);
  box-shadow:
    0 0 0 3px rgba(0, 120, 212, 0.12);
}
.input-wrapper--disabled {
  background: var(--tint);
  opacity: 0.6;
}
.input-field {
  /* Auto-grow: the textarea height is driven by autoGrowInput() setting an
     inline height from scrollHeight. It MUST NOT be a flex-grow item — inside
     the column .input-wrapper, `flex: 1` (flex-basis:0) makes the flex layout
     ignore the inline height and collapse the field to min-height, so multi-line
     input never expanded. `flex: 0 0 auto` lets the inline height take effect;
     full width still comes from the wrapper's default align-items: stretch. */
  flex: 0 0 auto;
  width: 100%;
  background: transparent;
  border: none;
  color: var(--ink);
  font-size: var(--text-body-size);
  font-family: inherit;
  padding: 0;
  outline: none;
  line-height: var(--text-body-line);
  resize: none;
  overflow-y: hidden;
  max-height: 400px;
  min-height: 24px;
  box-sizing: border-box;
}
.input-field::placeholder {
  color: var(--text-muted);
}
.input-bottom-bar {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
  margin-top: 8px;
}
.input-bottom-left {
  display: flex;
  align-items: center;
  gap: 4px;
  min-width: 0;
}
.input-action-btn {
  position: relative;
  display: flex;
  align-items: center;
  gap: 5px;
  height: 32px;
  padding: 0 10px;
  border-radius: var(--radius);
  border: none;
  background: transparent;
  color: var(--text-muted);
  cursor: pointer;
  font-family: inherit;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 500;
  white-space: nowrap;
  transition:
    color var(--motion-fast),
    background var(--motion-fast),
    transform var(--motion-fast);
}
.input-action-btn:hover:not(:disabled) {
  background: var(--tint);
  color: var(--ink);
  transform: translateY(-1px);
}
.input-action-btn:disabled {
  opacity: 0.35;
  cursor: default;
}
.input-bottom-right {
  display: flex;
  flex-shrink: 0;
  align-items: center;
  gap: 8px;
}

/* Narrow composers keep the actions as icons; the label stays the button's
   accessible name. */
@media (max-width: 600px) {
  .input-action-btn {
    padding: 0 9px;
  }
  .input-action-btn svg {
    width: 16px;
    height: 16px;
  }
  .input-action-btn span {
    position: absolute;
    width: 1px;
    height: 1px;
    overflow: hidden;
    clip-path: inset(50%);
    white-space: nowrap;
  }
}
.action-btn {
  flex-shrink: 0;
  width: 36px;
  height: 36px;
  display: flex;
  align-items: center;
  justify-content: center;
  border-radius: 50%;
  border: none;
  cursor: pointer;
  transition:
    background var(--motion-fast),
    color var(--motion-fast),
    filter var(--motion-fast),
    transform var(--motion-fast);
}
.action-btn:active {
  transform: scale(0.96);
}
.action-btn:focus-visible {
  outline: 2px solid var(--accent);
  outline-offset: 2px;
}
.action-btn--active,
.action-btn--stop {
  background: var(--brand-gradient);
  color: var(--surface);
}
.action-btn--active:hover,
.action-btn--stop:hover {
  filter: brightness(0.9);
}
.action-btn--disabled {
  background: var(--border);
  color: var(--surface);
  cursor: default;
}

/* ── Tools sidebar (right) ── */
.tools-sidebar {
  width: 0;
  flex-shrink: 0;
  border-left: 1px solid var(--border);
  background: var(--surface);
  overflow: hidden;
  visibility: hidden;
  transition: width var(--motion-collapse);
  display: flex;
  flex-direction: column;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
}
.tools-sidebar--open {
  width: 300px;
  visibility: visible;
}
.tools-sidebar-backdrop {
  display: none;
}
.chat-view--hidden .tools-sidebar {
  transition: none;
}
.tools-sidebar-header {
  display: flex;
  align-items: center;
  gap: 8px;
  min-height: 48px;
  padding: 6px 8px 6px 12px;
  flex-shrink: 0; /* headers stay pinned while the pane's scroll area shrinks */
}
.tools-sidebar-header .st-count {
  margin-left: auto;
}
.tools-sidebar-close {
  flex: 0 0 auto;
  width: 32px;
  height: 32px;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  border: none;
  border-radius: var(--radius);
  background: transparent;
  color: var(--text-muted);
  cursor: pointer;
  transition:
    background var(--motion-fast),
    color var(--motion-fast);
}
.tools-sidebar-close:hover {
  background: var(--hover);
  color: var(--ink);
}
.tools-sidebar-header-text {
  display: flex;
  flex-direction: column;
  gap: 2px;
  min-width: 0;
}
.tools-sidebar-title {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 500;
  color: var(--ink);
}
.tools-sidebar-status {
  display: inline-flex;
  align-items: center;
  gap: 5px;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-weight: 500;
  color: var(--text-muted);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
.tools-sidebar-status-text {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.tools-sidebar-status-dot {
  width: 8px;
  height: 8px;
  border-radius: 50%;
  background: var(--border);
  flex-shrink: 0;
}
.tools-sidebar-status-dot--live {
  background: var(--success);
  box-shadow: 0 0 0 0 rgba(26, 127, 55, 0.5);
  animation: agent-pulse 1.4s ease-out infinite;
}
@keyframes agent-pulse {
  0% {
    box-shadow: 0 0 0 0 rgba(26, 127, 55, 0.45);
  }
  70% {
    box-shadow: 0 0 0 6px rgba(26, 127, 55, 0);
  }
  100% {
    box-shadow: 0 0 0 0 rgba(26, 127, 55, 0);
  }
}
.tools-sidebar-scroll {
  flex: 1;
  overflow-y: auto;
  padding: 4px 8px 8px;
  scrollbar-width: thin;
}
/* ── Right sidebar split: Agent (top) + Conversations + Jobs ──
   Each pane is a 2-row grid (header / content). The LAYOUT swap is instant
   (animating pane sizes makes sibling panes reflow every frame = jumping),
   but the revealed content slides + fades in — transform/opacity only, so
   it's buttery with zero layout work. Collapse hides immediately. */
.tools-sidebar-pane {
  display: grid;
  grid-template-rows: auto 1fr;
  min-height: 0;
  transition:
    grid-template-rows var(--motion-collapse),
    max-height var(--motion-collapse);
}
.tools-sidebar-pane > .tools-sidebar-scroll {
  min-height: 0;
  opacity: 1;
  transform: translateY(0);
  transition:
    opacity var(--motion-enter),
    transform var(--motion-enter),
    padding var(--motion-collapse);
}
.tools-sidebar-pane--collapsed > .tools-sidebar-scroll {
  opacity: 0;
  transform: translateY(-8px);
}
.tools-sidebar-pane--collapsed > .tools-sidebar-scroll {
  /* the 0fr row removes the content; also remove the scroll padding so the
     pane lands exactly on its header height, no leftover sliver */
  padding-top: 0;
  padding-bottom: 0;
}
.tools-sidebar-pane--agent {
  /* basis 0: space is split by GROW FACTOR, never by content size — a run
     with 80+ tool calls must scroll inside its pane, not crush the
     Conversations/Jobs panes below it. */
  flex: 1 1 0;
  min-height: 120px;
}
.tools-sidebar-pane--sessions {
  flex: 1 1 0;
  min-height: 140px;
  border-top: 1px solid var(--border);
  background: var(--tint);
}
/* Collapsed pane = just its header; the content row glides to zero and the
   freed space flows to whichever pane(s) remain expanded — collapse two and
   the third gets everything. (basis auto here: with the expanded panes on
   basis 0, a collapsed pane must size to its header, not to 0.) */
.tools-sidebar-pane--collapsed {
  grid-template-rows: auto 0fr;
  flex: 0 0 auto !important;
  min-height: 0 !important;
  max-height: none !important;
}
.tools-sidebar-pane--collapsed .tools-sidebar-scroll {
  overflow: hidden;
}
/* Focus mode for Jobs: when both other panes are collapsed, lift the 42%
   cap so the jobs list can use the whole sidebar. */
.tools-sidebar:has(
    .tools-sidebar-pane--agent.tools-sidebar-pane--collapsed
  ):has(.tools-sidebar-pane--sessions.tools-sidebar-pane--collapsed)
  .tools-sidebar-pane--jobs:not(.tools-sidebar-pane--collapsed) {
  flex-grow: 1;
  max-height: none;
}
.sessions-new-btn {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  padding: 6px 10px;
  border: none;
  border-radius: var(--radius);
  background: transparent;
  color: var(--text-muted);
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 500;
  transition:
    background var(--motion-fast),
    color var(--motion-fast);
}
.sessions-new-btn:hover:not(:disabled) {
  background: var(--hover);
  color: var(--ink);
}
.sessions-new-btn:disabled {
  opacity: 0.5;
  cursor: not-allowed;
}
.sessions-scroll {
  padding: 4px 8px 8px;
}
.sidebar .sessions-scroll,
.sidebar .jobs-scroll,
.tools-sidebar-nav .sessions-scroll,
.tools-sidebar-nav .jobs-scroll {
  padding: 2px 0 8px;
}
/* Session and job lists share the top half and scroll independently of activity. */
.tools-sidebar-nav {
  flex: 1 1 auto;
  min-height: 0;
  overflow-y: auto;
  padding: 0 0 8px;
  scrollbar-width: thin;
}
.tools-sidebar-nav--split {
  flex: 0 0 50%;
  max-height: 50%;
  /* Two rows, Sessions then Jobs: each list scrolls inside its own row, so both
     headings stay in view however many sessions there are. */
  display: flex;
  flex-direction: column;
  overflow: hidden;
}
.rail-slot {
  display: flex;
  flex-direction: column;
  min-height: 0;
  flex: 0 1 auto;
}
.rail-slot--jobs {
  flex: 0 0 auto;
  max-height: 50%;
}
.rail-slot > .sidebar-category {
  display: flex;
  flex-direction: column;
  min-height: 0;
}
.rail-slot .sessions-scroll:not(.collapse-body--collapsed),
.rail-slot .jobs-scroll:not(.collapse-body--collapsed) {
  min-height: 0;
  max-height: none;
  overflow-y: auto;
  scrollbar-width: thin;
}
.tools-sidebar-nav:not(:has(.sidebar-category)) {
  display: none;
}
.tools-sidebar-nav .sidebar-category--border {
  margin-top: 4px;
}
.tools-sidebar-nav:has(.sidebar-category) + .tools-sidebar-pane--agent {
  border-top: 1px solid var(--border);
}
/* ── Scheduled jobs pane ── */
.tools-sidebar-pane--jobs {
  /* Sized by content up to 42% of the sidebar, but allowed to SHRINK when
     the window is short — the pane's own scroll area takes over instead of
     clipping. Grid rows (header/content) come from .tools-sidebar-pane. */
  flex: 0 1 auto;
  max-height: 42%;
  min-height: 36px; /* never less than the header — the pane stays reachable */
  border-top: 1px solid var(--border);
}
.jobs-scroll {
  overflow-y: auto;
}
/* In the left menu the jobs list sits above the prompts: past about four rows
   it scrolls instead of pushing them down. The right rail has no prompts under
   it, so the list uses the rail and the rail scrolls. */
.sidebar .jobs-scroll:not(.collapse-body--collapsed) {
  max-height: 236px;
}
.jobs-header-label {
  flex: 1;
  min-width: 0;
  padding-top: 6px;
  padding-bottom: 6px;
}
.jobs-header-toggle {
  cursor: pointer;
  user-select: none;
}
.jobs-chevron {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  color: var(--text-muted);
  transform-origin: center;
  transition:
    transform var(--motion-collapse),
    color var(--motion-fast);
}
.jobs-chevron--collapsed {
  transform: rotate(-90deg);
}
.jobs-header-toggle:hover .jobs-chevron {
  color: var(--accent);
}
.jobs-attention {
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  color: var(--danger);
  font-weight: 500;
  margin-left: 4px;
}
.jobs-header-toggle:focus-visible {
  outline: 2px solid var(--accent);
  outline-offset: 2px;
  border-radius: var(--radius);
}
/* Template picker: a grid of plain prefill buttons inside the form. */
.job-tpl-label {
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 500;
  color: var(--ink);
}
.job-tpl-grid {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: 8px;
}
.job-tpl {
  display: flex;
  align-items: center;
  min-width: 0;
  font: inherit;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  padding: 8px 12px;
  border: 1px solid var(--border);
  border-radius: var(--radius);
  background: var(--surface);
  color: var(--ink);
  cursor: pointer;
  transition:
    border-color var(--motion-fast),
    background var(--motion-fast);
}
.job-tpl:hover {
  background: var(--hover);
}
.job-tpl--selected {
  border-color: var(--accent);
  background: var(--accent-soft);
  color: var(--accent);
}
.job-tpl-name {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.job-row--paused .session-row-title {
  color: var(--text-muted);
}
/* Alive: enabled + waiting for its next run — calm blue "breathing" glow so a
   returning user instantly sees the job is armed. Distinct from the green
   agent-pulse used while a run is actually executing. */
.job-dot--alive {
  background: var(--accent);
  animation: job-breathe 2.6s ease-in-out infinite;
}
@keyframes job-breathe {
  0%,
  100% {
    box-shadow: 0 0 0 0 rgba(0, 120, 212, 0.45);
    opacity: 1;
  }
  50% {
    box-shadow: 0 0 0 5px rgba(0, 120, 212, 0);
    opacity: 0.55;
  }
}
/* Dead: failed or auth-expired — urgent slow red pulse that draws the eye to
   the "reconnect Azure" hint without being frantic. */
.job-dot--dead {
  background: var(--danger);
  animation: job-dead-pulse 2s ease-in-out infinite;
}
@keyframes job-dead-pulse {
  0%,
  100% {
    box-shadow: 0 0 0 0 rgba(207, 34, 46, 0.4);
  }
  50% {
    box-shadow: 0 0 0 5px rgba(207, 34, 46, 0);
  }
}
.job-time--running {
  color: var(--success);
  font-weight: 500;
}
.job-time--dead {
  color: var(--danger);
  font-weight: 500;
}
/* ── Run-immediately checkbox in the create modal ── */
.job-runnow {
  display: flex;
  align-items: flex-start;
  gap: 8px;
  margin-top: 8px;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  color: var(--ink);
  cursor: pointer;
  user-select: none;
}
.job-runnow input {
  margin-top: 4px;
  accent-color: var(--accent);
  cursor: pointer;
}
.job-runnow-hint {
  color: var(--text-muted);
}
/* Job row actions: one "⋯" button; its menu renders at the page root. */
.job-actions {
  flex: 0 0 auto;
  display: flex;
  align-items: center;
}
.job-menu-btn {
  width: 32px;
  height: 32px;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  border: none;
  border-radius: var(--radius);
  background: transparent;
  color: var(--text-muted);
  cursor: pointer;
  transition:
    background var(--motion-fast),
    color var(--motion-fast);
}
.job-menu-btn:hover,
.job-menu-btn[aria-expanded="true"] {
  background: var(--hover);
  color: var(--ink);
}
.job-menu {
  position: fixed;
  z-index: 400;
  width: 176px;
  padding: 4px;
  display: flex;
  flex-direction: column;
  background: var(--surface);
  border: 1px solid var(--border);
  border-radius: var(--radius);
  box-shadow: var(--shadow);
  font-family: var(--font-sans);
}
.job-menu-item {
  display: flex;
  align-items: center;
  gap: 8px;
  width: 100%;
  padding: 8px 12px;
  border: none;
  border-radius: var(--radius);
  background: transparent;
  font: inherit;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  color: var(--ink);
  text-align: left;
  cursor: pointer;
}
.job-menu-item:hover:not(:disabled) {
  background: var(--hover);
}
.job-menu-item:disabled {
  opacity: 0.5;
  cursor: default;
}
.job-menu-item--danger {
  color: var(--danger);
}
.job-form {
  padding: 10px 12px;
  border-bottom: 1px solid var(--border);
  display: flex;
  flex-direction: column;
  gap: 7px;
}
.job-form-input,
.job-form-prompt,
.job-form-select {
  width: 100%;
  box-sizing: border-box;
  font: inherit;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  padding: 8px 12px;
  border: 1px solid var(--border);
  border-radius: var(--radius);
  background: var(--surface);
  color: var(--ink);
}
.job-form-prompt {
  resize: vertical;
  min-height: 58px;
}
.job-form-input:focus,
.job-form-prompt:focus,
.job-form-select:focus {
  outline: none;
  border-color: var(--accent);
}
.job-form-actions {
  display: flex;
  gap: 8px;
}
.job-form-create {
  font: inherit;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 500;
  padding: 8px 16px;
  border: none;
  border-radius: var(--radius);
  background: var(--accent);
  color: #fff;
  cursor: pointer;
}
.job-form-create:disabled {
  opacity: 0.5;
  cursor: default;
}
.job-form-cancel {
  font: inherit;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  padding: 8px 16px;
  border: 1px solid var(--border);
  border-radius: var(--radius);
  background: var(--surface);
  color: var(--ink);
  cursor: pointer;
}
.job-form-error {
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  color: var(--danger);
}
.job-form-hint {
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  color: var(--text-muted);
}
/* ── New job modal sheet ── */
.job-modal-overlay {
  position: fixed;
  inset: 0;
  z-index: 3000;
  background: var(--backdrop);
  backdrop-filter: blur(3px);
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 24px;
  animation: job-overlay-in 0.15s ease;
}
@keyframes job-overlay-in {
  from {
    opacity: 0;
  }
  to {
    opacity: 1;
  }
}
.job-modal {
  width: min(680px, 100%);
  max-height: min(92vh, 840px);
  display: flex;
  flex-direction: column;
  background: var(--surface);
  border-radius: var(--radius-lg);
  box-shadow: var(--shadow);
  overflow: hidden;
  animation: job-modal-in 0.18s ease-out;
}
@keyframes job-modal-in {
  from {
    opacity: 0;
    transform: translateY(8px);
  }
  to {
    opacity: 1;
    transform: translateY(0);
  }
}
.job-modal-header {
  display: flex;
  align-items: flex-start;
  gap: 12px;
  padding: 20px 24px 16px;
  border-bottom: 1px solid var(--border);
}
.job-modal-heading {
  min-width: 0;
  flex: 1;
}
.job-modal-title {
  font-size: var(--text-title-size);
  line-height: var(--text-title-line);
  font-weight: 500;
  color: var(--ink);
}
.job-modal-subtitle {
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  color: var(--text-muted);
  margin-top: 4px;
}
.job-modal-close {
  flex: 0 0 auto;
  border: none;
  background: none;
  line-height: 1;
  color: var(--text-muted);
  cursor: pointer;
  padding: 6px;
  border-radius: var(--radius);
  transition:
    background var(--motion-fast),
    color var(--motion-fast);
}
.job-modal-close:hover {
  background: var(--hover);
  color: var(--ink);
}
.job-modal-body {
  padding: 16px 24px 20px;
  display: flex;
  flex-direction: column;
  gap: 8px;
  overflow-y: auto;
}
.job-modal-body > * {
  /* children keep their natural/auto-grown height — the BODY scrolls when
     content exceeds the sheet, instead of flex squashing the textarea */
  flex-shrink: 0;
}
.job-modal .job-tpl-grid {
  grid-template-columns: repeat(3, 1fr);
  margin-bottom: 8px;
}
.job-modal .job-tpl-label {
  margin-top: 8px;
}
.job-modal .job-form-prompt {
  /* auto-grown by autosizeJobPrompt() — never shows an inner scrollbar */
  resize: none;
  overflow-y: hidden;
}
.job-freq-row {
  display: flex;
  align-items: center;
  gap: 8px;
  flex-wrap: wrap;
}
.job-freq {
  font: inherit;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  padding: 8px 16px;
  border: 1px solid var(--border);
  border-radius: var(--radius);
  background: var(--surface);
  color: var(--ink);
  cursor: pointer;
  transition:
    border-color var(--motion-fast),
    background var(--motion-fast),
    color var(--motion-fast);
}
.job-freq:hover {
  background: var(--hover);
}
.job-freq--selected,
.job-freq--selected:hover {
  border-color: var(--accent);
  background: var(--accent-soft);
  color: var(--accent);
}
.job-freq-expiry {
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  color: var(--text-muted);
  margin-left: 4px;
}
.job-freq-custom {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
  margin-top: 8px;
}
.job-freq-custom-label {
  display: inline-flex;
  align-items: center;
  gap: 8px;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  color: var(--ink);
}
.job-freq-custom-input {
  width: 76px;
  font: inherit;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  text-align: center;
  padding: 8px;
  border: 1px solid var(--border);
  border-radius: var(--radius);
  color: var(--ink);
  background: var(--surface);
}
.job-freq-custom-input:focus {
  outline: none;
  border-color: var(--accent);
  box-shadow: 0 0 0 3px var(--accent-soft-strong);
}
.job-modal-footer {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
  padding: 16px 24px;
  border-top: 1px solid var(--border);
}
.job-modal .job-form-actions {
  display: flex;
  gap: 8px;
}
.job-modal .job-form-create {
  transition: background var(--motion-fast);
}
.job-modal .job-form-create:hover:not(:disabled) {
  background: var(--accent-hover);
}
/* Chat list: a search box once the list is long, and date-group labels. */
.chat-search {
  display: block;
  width: calc(100% - 24px);
  margin: 4px 12px 6px;
  padding: 6px 12px;
  border: 1px solid var(--border);
  border-radius: var(--radius);
  background: var(--surface);
  font: inherit;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  color: var(--ink);
}
.chat-search::placeholder {
  color: var(--text-muted);
}
.chat-search-empty {
  margin: 4px 24px;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  color: var(--text-muted);
}
.session-group-label {
  padding: 10px 24px 2px;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-weight: 500;
  color: var(--text-muted);
}
.session-row {
  display: flex;
  align-items: center;
  gap: 8px;
  width: calc(100% - 24px);
  min-height: 44px;
  margin: 1px 12px;
  padding: 8px 12px;
  border: 1px solid transparent;
  border-radius: var(--radius);
  background: transparent;
  cursor: pointer;
  transition:
    background var(--motion-fast),
    box-shadow var(--motion-fast),
    color var(--motion-fast);
  position: relative;
  animation: sidebar-row-enter var(--motion-enter) both;
}
.session-row:hover {
  background: var(--hover);
  box-shadow: none;
}
.session-row--current {
  background: var(--selected);
}
.session-row--current:hover {
  background: var(--selected);
}
.sessions-delete-error {
  margin: 4px 8px 6px;
  padding: 6px 8px;
  border-left: 3px solid var(--danger);
  background: var(--danger-soft);
  color: var(--danger);
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
}
.session-row-main {
  flex: 1;
  min-width: 0;
  display: flex;
  flex-direction: column;
  gap: 1px;
}
.session-row-title {
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 400;
  color: var(--ink);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
.session-row-time {
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  color: var(--text-muted);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
.session-row-delete {
  flex-shrink: 0;
  width: 20px;
  height: 20px;
  border: none;
  background: transparent;
  border-radius: var(--radius);
  font-size: var(--text-body-size);
  line-height: 1;
  color: var(--text-muted);
  cursor: pointer;
  opacity: 0;
  transition:
    opacity 0.12s,
    background 0.12s,
    color 0.12s;
}
.session-row-delete--conversation {
  width: 28px;
  height: 28px;
  display: inline-flex;
  align-items: center;
  justify-content: center;
}
.session-row:hover .session-row-delete {
  opacity: 1;
}
.session-row:focus-within .session-row-delete {
  opacity: 1;
}
.session-row-delete:hover:not(:disabled) {
  background: var(--danger-soft);
  color: var(--danger);
}
.session-row-delete:disabled {
  cursor: not-allowed;
  opacity: 0.4;
}
@media (hover: none), (pointer: coarse) {
  .session-row-delete {
    opacity: 1;
  }
}
.st-count {
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-weight: 500;
  background: var(--tint);
  color: var(--text-muted);
  border-radius: 999px;
  padding: 1px 8px;
  min-width: 20px;
  text-align: center;
}
.st-icon {
  width: 16px;
  height: 16px;
  flex-shrink: 0;
}
.st-icon--spin {
  color: var(--accent);
  animation: icon-spin 0.9s linear infinite;
}
@keyframes icon-spin {
  to {
    transform: rotate(360deg);
  }
}
.st-icon--ok {
  color: var(--success);
  animation: icon-pop 0.3s ease-out;
}
.st-icon--fail {
  color: var(--danger);
}
.st-icon--notice {
  color: var(--warning);
}
@keyframes icon-pop {
  0% {
    transform: scale(0);
    opacity: 0;
  }
  60% {
    transform: scale(1.2);
  }
  100% {
    transform: scale(1);
    opacity: 1;
  }
}
.st-row {
  display: flex;
  align-items: center;
  gap: 8px;
  min-height: 44px;
  margin: 2px 0;
  padding: 8px 10px;
  border-radius: var(--radius);
  cursor: default;
  user-select: none;
  transition:
    background var(--motion-fast),
    color var(--motion-fast);
  animation: sidebar-row-enter var(--motion-enter) both;
}
.st-row:hover {
  background: var(--hover);
}
.st-row--clickable {
  cursor: pointer;
}
.st-row--running {
  background: var(--accent-soft);
}
.st-name {
  flex: 1;
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  color: var(--ink);
  font-weight: 400;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
}
.st-time {
  flex-shrink: 0;
  color: var(--text-muted);
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-variant-numeric: tabular-nums;
}

/* ── Execution groups: one per question ── */
.st-group {
  margin: 0 0 6px;
  border: 1px solid var(--border);
  border-radius: var(--radius);
  background: var(--surface);
}
.st-group--open {
  border-color: var(--accent-soft-strong);
}
.st-group-head {
  display: grid;
  grid-template-columns: auto minmax(0, 1fr) auto;
  align-items: center;
  column-gap: 8px;
  row-gap: 4px;
  width: 100%;
  padding: 8px 10px;
  border: 0;
  border-radius: var(--radius);
  background: transparent;
  color: var(--ink);
  font: inherit;
  text-align: left;
  cursor: pointer;
}
.st-group-head:hover {
  background: var(--hover);
}
.st-group-head:focus-visible {
  outline: 2px solid var(--accent);
  outline-offset: -2px;
}
.st-group-q {
  padding: 1px 6px;
  border-radius: var(--radius);
  background: var(--accent-soft);
  color: var(--accent-hover);
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-weight: 500;
  font-variant-numeric: tabular-nums;
}
.st-group-text {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  font-weight: 500;
}
.st-group-chevron {
  color: var(--text-muted);
  transform: rotate(-90deg);
  transition: transform var(--motion-fast);
}
.st-group--open .st-group-chevron {
  transform: none;
}
.st-group-meta,
.st-group-kinds {
  grid-column: 2 / 4;
  color: var(--text-muted);
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
}
.st-group-meta {
  display: flex;
  flex-wrap: wrap;
  gap: 4px;
}
.st-group-failed {
  color: var(--danger);
  font-weight: 500;
}
.st-group-live {
  color: var(--accent);
  font-weight: 500;
}
.st-group-kinds {
  display: flex;
  flex-wrap: wrap;
  gap: 4px;
}
.st-kind {
  padding: 1px 7px;
  border-radius: var(--radius);
  background: var(--hover);
  white-space: nowrap;
}
.st-kind b {
  color: var(--ink);
  font-weight: 500;
}
.st-group-body {
  padding: 0 4px 4px;
  border-top: 1px solid var(--border);
}

/* ── Cooling-down ghost row (ephemeral, 429/5xx) ── */
/* Same row chrome as .st-row (size, padding, font weight 400, height);
   only the background + text colour differ so the user can spot retries.
   Gradient mirrors the Azure top bar (#005a9e → #0078d4 → #0098e0) and
   sweeps horizontally — never goes to white so dark blues stay readable. */
.st-row--cooler {
  cursor: pointer;
  position: relative;
  flex-wrap: wrap;
  background: var(--accent-soft);
  border: 1px solid var(--accent-soft-strong);
  animation:
    sidebar-row-enter var(--motion-enter) both,
    cool-sweep 2.4s linear infinite;
}
.st-row--cooler:hover {
  background: var(--accent-soft-strong);
}
.st-row--cooler .st-name,
.st-row--cooler .st-time {
  color: var(--ink);
}
.st-icon--cooler {
  color: var(--accent);
}
.st-cooler-detail {
  flex-basis: 100%;
  margin-top: 6px;
  padding: 10px 12px;
  background: var(--surface);
  border: 1px solid var(--border);
  border-radius: var(--radius);
  color: var(--text-muted);
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  cursor: default;
  animation: detail-open var(--motion-collapse) both;
}
.st-cooler-row {
  margin-bottom: 2px;
}
.st-cooler-row strong {
  color: var(--ink);
  font-weight: 500;
  margin-right: 4px;
}
.st-cooler-url code {
  background: var(--tint);
  padding: 2px 4px;
  border-radius: var(--radius);
  font-family: inherit;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  word-break: break-all;
  display: inline-block;
  max-width: 100%;
}
@keyframes cool-sweep {
  0% {
    box-shadow: inset 0 0 0 0 rgba(0, 120, 212, 0.18);
  }
  100% {
    box-shadow: inset 0 0 0 999px rgba(0, 120, 212, 0);
  }
}
@keyframes sidebar-row-enter {
  from {
    opacity: 0;
    transform: translateY(8px);
  }
  to {
    opacity: 1;
    transform: translateY(0);
  }
}
@keyframes detail-open {
  from {
    opacity: 0;
    transform: translateY(-4px);
  }
  to {
    opacity: 1;
    transform: translateY(0);
  }
}

/* ── Tool popover ── */
.tool-popover {
  position: fixed;
  z-index: 9999;
  top: 50%;
  left: 50%;
  transform: translate(-50%, -50%);
  width: 800px;
  max-width: 90vw;
  max-height: 85vh;
  background: var(--surface);
  border: 1px solid var(--border);
  border-radius: var(--radius);
  box-shadow: var(--shadow);
  overflow: hidden;
  display: flex;
  flex-direction: column;
  animation: popover-in 0.15s ease-out;
  font-family: inherit;
}
@keyframes popover-in {
  from {
    opacity: 0;
    transform: translate(-50%, -50%) scale(0.95);
  }
  to {
    opacity: 1;
    transform: translate(-50%, -50%) scale(1);
  }
}
.tool-popover-header {
  display: flex;
  align-items: center;
  gap: 12px;
  padding: 14px 20px;
  border-bottom: 1px solid var(--border);
  background: var(--tint);
}
.tool-popover-name {
  font-size: var(--text-body-size);
  line-height: var(--text-body-line);
  font-weight: 500;
  color: var(--ink);
  flex: 1;
}
.tool-popover-time {
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  color: var(--text-muted);
}
.tool-popover-close {
  background: none;
  border: none;
  font-size: var(--text-title-size);
  color: var(--text-muted);
  cursor: pointer;
  padding: 0 4px;
  line-height: 1;
}
.tool-popover-close:hover {
  color: var(--ink);
}
.tool-popover-section {
  padding: 12px 20px;
  border-bottom: 1px solid var(--border);
}
.tool-popover-section:last-child {
  border-bottom: none;
}
.tool-popover-body {
  flex: 1 1 auto;
  min-height: 0;
  overflow-y: auto;
  scrollbar-width: thin;
}
.tool-popover-label {
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-weight: 500;
  color: var(--text-muted);
  margin-bottom: 6px;
}
.tool-popover-pre {
  background: var(--code-bg);
  border: 1px solid #21262d;
  border-radius: var(--radius);
  padding: 12px 14px;
  margin: 0;
  font-family: var(--font-mono);
  font-size: var(--text-caption-size);
  font-variant-ligatures: none;
  white-space: pre-wrap;
  word-break: break-word;
  max-height: 500px;
  overflow-y: auto;
  line-height: var(--text-caption-line);
  color: #e6edf3;
  scrollbar-width: thin;
  -webkit-font-smoothing: antialiased;
}
.tool-popover-pre code {
  background: transparent;
  padding: 0;
  font: inherit;
  color: inherit;
  display: block;
}
/* Force white-dominant scheme regardless of hljs theme */
.tool-popover-pre :deep(.hljs),
.tool-popover-pre :deep(.hljs-attr),
.tool-popover-pre :deep(.hljs-string),
.tool-popover-pre :deep(.hljs-number),
.tool-popover-pre :deep(.hljs-literal),
.tool-popover-pre :deep(.hljs-keyword),
.tool-popover-pre :deep(.hljs-punctuation),
.tool-popover-pre :deep(.hljs-built_in) {
  color: #ffffff !important;
  background: transparent !important;
}
/* Subtle accent to keep keys/strings distinguishable */
.tool-popover-pre :deep(.hljs-attr) {
  color: #79c0ff !important;
}
.tool-popover-pre :deep(.hljs-string) {
  color: #d2e4ff !important;
}
.tool-popover-pre :deep(.hljs-number),
.tool-popover-pre :deep(.hljs-literal) {
  color: #f5b483 !important;
}
.tool-popover-pre--error {
  color: #ffa198;
  background: #2d1418;
  border-color: #f85149;
}

/* ── Auth buttons ── */
.login-btn {
  display: flex;
  align-items: center;
  gap: 8px;
  width: 100%;
  padding: 9px 14px;
  border-radius: var(--radius);
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 500;
  cursor: pointer;
  transition:
    background var(--motion-fast),
    color var(--motion-fast);
  justify-content: center;
  border: none;
}
.login-btn--github {
  background: var(--ink);
  color: #fff;
}
.login-btn--github:hover:not(:disabled) {
  background: #2b2b2b;
}
.login-btn:disabled,
.azure-connect-btn:disabled {
  opacity: 0.7;
  cursor: wait;
}
.auth-spinner {
  width: 16px;
  height: 16px;
  border: 2px solid rgba(255, 255, 255, 0.3);
  border-top-color: #fff;
  border-radius: 50%;
  animation: auth-spin 0.6s linear infinite;
  flex-shrink: 0;
}
.auth-spinner--azure {
  border-color: var(--accent-soft-strong);
  border-top-color: var(--accent);
}
@keyframes auth-spin {
  to {
    transform: rotate(360deg);
  }
}

/* ── Auth overlay ── */
.auth-overlay {
  position: fixed;
  inset: 0;
  z-index: 9999;
  display: flex;
  align-items: center;
  justify-content: center;
  background: rgba(255, 255, 255, 0.85);
  backdrop-filter: blur(4px);
  animation: auth-overlay-in 0.2s ease;
}
@keyframes auth-overlay-in {
  from {
    opacity: 0;
  }
  to {
    opacity: 1;
  }
}
.auth-overlay-card {
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: 16px;
  padding: 40px 48px;
  border-radius: var(--radius);
  background: var(--surface);
  box-shadow: var(--shadow);
}
.auth-overlay-spinner {
  width: 40px;
  height: 40px;
  border: 3px solid rgba(0, 120, 212, 0.15);
  border-top-color: var(--accent);
  border-radius: 50%;
  animation: auth-spin 0.7s linear infinite;
}
.auth-overlay-text {
  font-size: var(--text-body-size);
  line-height: var(--text-body-line);
  font-weight: 500;
  color: var(--ink);
  margin: 0;
}
.auth-overlay-sub {
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  color: var(--text-muted);
  margin: 0;
}

/* ── Misc sidebar elements ── */
.new-chat-btn {
  display: flex;
  align-items: center;
  gap: 6px;
  width: 100%;
  padding: 7px 12px;
  border-radius: var(--radius);
  border: 1px solid var(--border);
  background: var(--surface);
  color: var(--ink);
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 500;
  cursor: pointer;
  transition:
    background var(--motion-fast),
    color var(--motion-fast);
}
.new-chat-btn:hover {
  background: var(--hover);
}
.sidebar-user {
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 4px 4px;
}
.sidebar-user-avatar {
  width: 28px;
  height: 28px;
  border-radius: 50%;
  flex-shrink: 0;
}
.sidebar-user-info {
  display: flex;
  flex-direction: column;
  flex: 1;
  min-width: 0;
}
.sidebar-user-name {
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 500;
  color: var(--ink);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
.sidebar-user-login {
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  color: var(--text-muted);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
.sidebar-logout-btn {
  flex-shrink: 0;
  background: transparent;
  border: none;
  color: var(--text-muted);
  cursor: pointer;
  padding: 4px;
  border-radius: var(--radius);
  display: flex;
  align-items: center;
  justify-content: center;
  transition:
    background var(--motion-fast),
    color var(--motion-fast);
}
.sidebar-logout-btn:hover {
  color: var(--danger);
  background: var(--danger-soft);
}
.model-selector {
  padding: 4px 0 8px;
  border-bottom: 1px solid var(--border);
  margin-bottom: 4px;
}
.model-selector-label {
  display: block;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-weight: 500;
  color: var(--text-muted);
  margin-bottom: 4px;
}
.model-selector-select {
  width: 100%;
  padding: 5px 8px;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  border: 1px solid var(--border);
  border-radius: var(--radius);
  background: var(--surface);
  color: var(--ink);
  cursor: pointer;
  outline: none;
}

.html-deck-card-btn {
  flex-shrink: 0;
  display: inline-flex;
  align-items: center;
  padding: 7px 16px;
  border-radius: var(--radius);
  background: var(--accent);
  color: #fff;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 500;
  text-decoration: none;
  border: none;
  transition: background var(--motion-fast);
  cursor: pointer;
}
.html-deck-card-btn:hover {
  background: var(--accent-hover);
}
.html-deck-card-btn--preview {
  color: var(--ink);
  background: var(--surface);
  border: 1px solid var(--border);
}
.html-deck-card-btn--preview:hover {
  background: var(--hover);
}

.deck-preview-overlay {
  position: fixed;
  inset: 0;
  z-index: 4000;
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 20px;
  background: var(--backdrop);
  backdrop-filter: blur(3px);
  outline: none;
}
.deck-preview-modal {
  width: min(1180px, 96vw);
  height: min(820px, 92vh);
  display: grid;
  grid-template-rows: auto 1fr;
  overflow: hidden;
  border-radius: var(--radius);
  background: var(--surface);
  box-shadow: var(--shadow);
}
.deck-preview-header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 16px;
  padding: 12px 16px;
  border-bottom: 1px solid var(--border);
}
.deck-preview-title {
  color: var(--ink);
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 500;
}
.deck-preview-filename {
  margin-top: 2px;
  color: var(--text-muted);
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
}
.deck-preview-close {
  width: 32px;
  height: 32px;
  border: 0;
  border-radius: var(--radius);
  background: transparent;
  color: var(--ink);
  font-size: var(--text-heading-size);
  line-height: 1;
  cursor: pointer;
}
.deck-preview-close:hover {
  background: var(--hover);
}
.deck-preview-body {
  min-height: 0;
  padding: 10px;
  background: var(--ink);
}
.deck-preview-frame {
  width: 100%;
  height: 100%;
  border: 0;
  border-radius: var(--radius);
  background: var(--surface);
}
.deck-preview-status {
  height: 100%;
  display: grid;
  place-items: center;
  color: #fff;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
}
.deck-preview-status--error {
  color: #ffb3b3;
}

/* ── Follow-up buttons ── */
.follow-up-buttons {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  margin-top: 12px;
}
.follow-up-btn {
  background: var(--surface);
  color: var(--ink);
  border: 1px solid var(--border);
  border-radius: var(--radius);
  padding: 8px 14px;
  font: inherit;
  font-size: var(--text-label-size);
  cursor: pointer;
  line-height: var(--text-label-line);
  text-align: left;
  box-shadow: none;
  transition: background var(--motion-fast);
}
.follow-up-btn:hover {
  background: var(--hover);
  border-color: var(--border);
  box-shadow: none;
  transform: none;
}

/* Quiet actions under the latest answer: a deck or a script from it. */
.answer-actions {
  display: flex;
  flex-wrap: wrap;
  gap: 4px;
  margin-top: 8px;
}
.answer-action {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  padding: 6px 10px;
  border: none;
  border-radius: var(--radius);
  background: transparent;
  font: inherit;
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  color: var(--text-muted);
  cursor: pointer;
  transition:
    background var(--motion-fast),
    color var(--motion-fast);
}
.answer-action:hover:not(:disabled) {
  background: var(--hover);
  color: var(--ink);
}
.answer-action:disabled {
  opacity: 0.5;
  cursor: default;
}
.answer-action--icon {
  padding: 6px 8px;
}
.answer-action[aria-pressed="true"] {
  background: var(--accent-soft);
  color: var(--accent);
}
/* After a Poor answer rating the Feedback button asks what went wrong. */
.answer-action--invite {
  color: var(--accent);
}
.answer-evidence--notice {
  border: 1px solid var(--warning-border);
  color: var(--ink);
  text-align: left;
  white-space: normal;
  max-width: 100%;
}

/* Job row "⋯": revealed on hover or focus, always on touch screens. */
.job-row .job-menu-btn {
  opacity: 0;
}
.job-row:hover .job-menu-btn,
.job-row:focus-within .job-menu-btn,
.job-row .job-menu-btn[aria-expanded="true"] {
  opacity: 1;
}
@media (hover: none), (pointer: coarse) {
  .job-row .job-menu-btn {
    opacity: 1;
  }
}

/* Account footer: the subscription list. */
.azure-connect {
  display: flex;
  flex-direction: column;
}
.footer-subscriptions {
  max-height: 240px;
  overflow-y: auto;
  border: 1px solid var(--border);
  border-radius: var(--radius);
}
.footer-subscriptions .sidebar-sub {
  padding: 8px 12px;
}
.footer-subscriptions .sidebar-sub:last-child {
  border-bottom: none;
}

/* Navigation prompt groups: one row per group, its questions below. */
.prompt-group-toggle {
  display: flex;
  align-items: baseline;
  gap: 8px;
  width: calc(100% - 24px);
  min-height: 40px;
  margin: 1px 12px;
  padding: 8px 12px;
  border: none;
  border-radius: var(--radius);
  background: transparent;
  font: inherit;
  text-align: left;
  cursor: pointer;
  transition: background var(--motion-fast);
}
.prompt-group-toggle:hover {
  background: var(--hover);
}
.prompt-group-label {
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  color: var(--ink);
}
.prompt-group-subtitle {
  flex: 1;
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  color: var(--text-muted);
}
.prompt-group-toggle .collapse-chevron {
  margin-left: auto;
  align-self: center;
  color: var(--text-muted);
}
.prompt-group .sidebar-question {
  padding-left: 24px;
}

/* ── Mobile ── */
.mobile-auth-bar {
  display: none;
  align-items: center;
  gap: 8px;
  padding: 0 12px 4px;
  flex-wrap: wrap;
  justify-content: center;
}
.mobile-auth-btn {
  display: inline-flex;
  align-items: center;
  gap: 8px;
  padding: 10px 22px;
  border-radius: var(--radius);
  font-size: var(--text-label-size);
  line-height: var(--text-label-line);
  font-weight: 500;
  font-family: inherit;
  cursor: pointer;
  transition:
    background var(--motion-fast),
    color var(--motion-fast);
  border: none;
  min-height: 40px;
}
.mobile-auth-btn--github {
  background: var(--ink);
  color: #fff;
}
.mobile-auth-btn--github:hover:not(:disabled) {
  background: #2b2b2b;
}
.mobile-auth-btn--azure {
  background: var(--surface);
  color: var(--ink);
  border: 1px solid var(--border);
}
.mobile-auth-btn--azure:hover:not(:disabled) {
  background: var(--hover);
  color: var(--accent);
}
.mobile-auth-btn:disabled {
  opacity: 0.7;
  cursor: wait;
}
.mobile-auth-item {
  display: flex;
  align-items: center;
}
.mobile-azure-status {
  gap: 5px;
  padding: 4px 10px;
  border-radius: var(--radius);
  background: var(--selected);
  border: 1px solid transparent;
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  color: var(--ink);
}
.mobile-azure-email {
  max-width: 100px;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
.mobile-user-info {
  gap: 6px;
  padding: 4px 8px;
  border-radius: var(--radius);
  background: var(--surface);
  border: 1px solid var(--border);
}
.mobile-user-avatar {
  width: 20px;
  height: 20px;
  border-radius: 50%;
}
.mobile-user-name {
  font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  font-weight: 500;
  color: var(--ink);
  max-width: 80px;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
.es-tagline-mobile {
  display: none;
  font-size: var(--text-label-size);
  color: var(--text-muted);
  margin: 8px 16px 0;
  padding: 0 16px;
  text-align: center;
  line-height: var(--text-label-line);
}

/* ── Responsive ── */
@media (max-width: 900px) {
  .sidebar {
    position: fixed;
    top: var(--portal-header-height);
    left: 0;
    bottom: 0;
    width: 80vw;
    max-width: 320px;
    z-index: 150;
    background: var(--surface);
    box-shadow: none;
    visibility: hidden;
    opacity: 1;
    border-right: 1px solid var(--border);
    transform: translateX(-100%);
    transition: transform 0.2s ease;
  }
  .sidebar--collapsed {
    width: 80vw;
    max-width: 320px;
    opacity: 1;
    transform: translateX(-100%);
    box-shadow: none;
  }
  .sidebar--mobile-open {
    visibility: visible;
    transform: translateX(0);
    box-shadow: var(--shadow);
  }
  .chat-view--hidden .sidebar {
    transition: none;
  }
  .sidebar-backdrop {
    display: block;
    position: fixed;
    inset: var(--portal-header-height) 0 0;
    z-index: 140;
    border: 0;
    background: var(--backdrop);
    cursor: pointer;
  }
  .tools-sidebar {
    display: none;
  }
  /* Opened from an answer's call count: the rail as a sheet over the chat. */
  .tools-sidebar.tools-sidebar--overlay {
    display: flex;
    position: fixed;
    top: var(--portal-header-height);
    right: 0;
    bottom: 0;
    width: min(92vw, 360px);
    z-index: 160;
    visibility: visible;
    box-shadow: var(--shadow);
  }
  .tools-sidebar-backdrop {
    display: block;
    position: fixed;
    inset: var(--portal-header-height) 0 0;
    z-index: 155;
    border: 0;
    background: var(--backdrop);
    cursor: pointer;
  }
  .tool-popover {
    display: none;
  }
  .portal-user-text {
    display: none;
  }
  .es-sub {
    font-size: var(--text-caption-size);
  line-height: var(--text-caption-line);
  }
  .es-tagline-mobile {
    display: none;
  }
  .es-headline {
    font-size: var(--text-heading-size);
  line-height: var(--text-heading-line);
  }
  .es-quick-grid {
    grid-template-columns: 1fr 1fr;
  }
  .es-diff-grid {
    grid-template-columns: 1fr;
  }
  .empty-state {
    padding: 8px 0;
    justify-content: flex-start;
    flex: 1;
  }
  .messages-inner {
    padding: 12px;
    max-width: 100%;
    flex: 1;
    display: flex;
    flex-direction: column;
  }
  .input-area {
    padding: 8px 12px;
    max-width: 100%;
  }
  .input-wrapper {
    border-radius: var(--radius-lg);
  }
  .input-pill-label {
    display: none;
  }
  .input-pill-btn {
    padding: 0;
    width: 32px;
    border: none;
    background: transparent;
  }
}
@media (max-width: 600px) {
  .es-features {
    grid-template-columns: 1fr;
  }
  .es-headline {
    font-size: var(--text-heading-size);
  line-height: var(--text-heading-line);
  }
}
@media (max-width: 900px) {
  .mobile-auth-bar {
    display: flex !important;
  }
  .es-tagline-mobile {
    display: block !important;
  }
}
.chat-view--hidden .message-row,
.chat-view--hidden .session-row,
.chat-view--hidden .collapse-body,
.chat-view--hidden .st-row,
.chat-view--hidden .st-cooler-detail {
  animation-play-state: paused;
  transition: none;
}
@media (prefers-reduced-motion: reduce) {
  .message-row,
  .session-row,
  .collapse-body,
  .collapse-chevron,
  .st-row,
  .st-cooler-detail,
  .tools-sidebar,
  .tools-sidebar-pane,
  .tools-sidebar-pane > .tools-sidebar-scroll,
  .jobs-chevron,
  .input-wrapper,
  .input-action-btn,
  .action-btn {
    animation: none !important;
    transition: none !important;
  }
}
</style>
