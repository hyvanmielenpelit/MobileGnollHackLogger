import { Component, EventEmitter, Input, OnChanges, OnInit, Output, SimpleChanges, inject, ChangeDetectionStrategy } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import {
  SettingsService,
  ApiModelDto,
  CONFIDENTIALITY_POSTURES,
  confidentialityPostureLabel
} from '../../services/settings.service';
import { AdminService, EndpointPolicySummaryDto } from '../../services/admin.service';
import { ModelAvailability, needsAttention } from '../model-availability/model-availability';
import { ModelAvailabilityNoticeComponent } from '../model-availability/model-availability-notice.component';
import { formatThinkingLevel } from '../../utils/model-badge-format.util';

export type DisplayNameMode = 'model_name' | 'model_id' | 'custom';

/** Admin only: where a system configuration's key comes from. */
export type ApiKeyChoice = 'default' | 'custom';

/** What the form knows about one provider's default key. `verified` is false only for Not verified. */
export interface DefaultKeyInfo {
  hasKey: boolean;
  keyHint: string | null;
  verified: boolean;
}

export interface AiModelFormResult {
  displayName: string;
  displayNameMode: DisplayNameMode;
  provider: string;
  modelId: string;
  thinkingLevel: string | null;
  reasoningMode: string | null;
  reasoningSummary: string | null;
  serviceTier: string | null;
  maxInputTokens: number | null;
  maxOutputTokens: number | null;
  apiKey?: string;
  /** Admin only. True uses the provider's default key; `apiKey` is then left out. */
  useDefaultApiKey?: boolean;
  isEnabled?: boolean;
  isSystemWide?: boolean;
  modelRole?: number;
  parallelExecutionMode?: number;
  note?: string | null;
  pricingMode?: string;
  inputPricePerMillion?: number | null;
  outputPricePerMillion?: number | null;
  cachedInputPricePerMillion?: number | null;
  /** Admin only. `postureVerifiedUtc` is what makes the posture operator-verified. */
  confidentialityPosture?: string | null;
  confidentialityNote?: string | null;
  postureAgreementRef?: string | null;
  postureVerifiedUtc?: string | null;
  dataRegion?: string | null;
  /** Admin only. Empty base URL means the provider's official public endpoint. */
  baseUrl?: string | null;
  customHeadersJson?: string | null;
  apiVersion?: string | null;
}

@Component({
    selector: 'app-ai-model-form',
    imports: [CommonModule, FormsModule, ModelAvailabilityNoticeComponent],
    templateUrl: './ai-model-form.component.html',
    changeDetection: ChangeDetectionStrategy.Eager,
    styleUrl: './ai-model-form.component.scss'
})
export class AiModelFormComponent implements OnInit, OnChanges {
  private settingsService = inject(SettingsService);
  private adminService = inject(AdminService);

  @Input() mode: 'add' | 'edit' = 'add';
  @Input() isAdmin: boolean = false;
  @Input() providers: string[] = ['OpenAI', 'Anthropic', 'Google'];
  @Input() initialProvider?: string;
  @Input() initialData?: any;
  @Input() saving: boolean = false;
  /** The server's refusal text from the last save attempt. The host clears it on the next one. */
  @Input() serverError: string | null = null;
  /** Admin only: provider → its default key, for the Default / Custom key choice. */
  @Input() defaultKeys: Record<string, DefaultKeyInfo> = {};
  /** Edit mode: the edited row's catalog availability; a model that needs attention gets a notice. */
  @Input() availability: ModelAvailability | null = null;

  readonly availabilityExtraText = 'Pick a model in the list above to switch, or save as is to keep it flagged.';

  get showAvailabilityNotice(): boolean {
    return this.mode === 'edit' && needsAttention(this.availability);
  }

  /** The edited row's name as it was opened. */
  get availabilityModelName(): string {
    return this.initialData?.displayName || this.initialData?.modelId || '';
  }

  @Output() save = new EventEmitter<AiModelFormResult>();
  @Output() cancel = new EventEmitter<void>();

  // Form fields
  displayName = '';
  displayNameMode: DisplayNameMode = 'model_name';
  customDisplayName = '';
  private needsDisplayNameModeInference = false;
  provider = '';
  modelId = '';
  customModelId = '';
  thinkingLevel = '';
  customThinkingLevel = '';
  reasoningMode = '';
  customReasoningMode = '';
  reasoningSummary = '';
  customReasoningSummary = '';
  serviceTier = '';
  customServiceTier = '';
  maxInputTokens: number | null = null;
  maxOutputTokens: number | null = null;
  pricingMode: 'default' | 'custom' = 'default';
  inputPricePerMillion: number | null = null;
  outputPricePerMillion: number | null = null;
  cachedInputPricePerMillion: number | null = null;

  // Admin fields
  apiKey = '';
  hasApiKey = false;
  /** The saved custom key's last four characters. Null for a default-key copy. */
  savedCustomKeyHint: string | null = null;
  isEnabled = true;
  isSystemWide = false;
  roleChat = true;
  roleTitle = true;
  roleBenchmark = false;
  parallelExecutionMode: number = 2;
  note: string | null = null;

  /** Admin only. Default is offered only while the provider has a default key and no Base URL is set. */
  apiKeyChoice: ApiKeyChoice = 'custom';
  /** Set once the administrator picks a choice; until then the form prefers Default where it may. */
  private apiKeyChoiceTouched = false;
  private initialized = false;
  /** The inline error when a configuration moved from Default to Custom is saved without a key. */
  customKeyError: string | null = null;

  /** The selected provider's default key, or null when it has none. */
  get defaultKeyInfo(): DefaultKeyInfo | null {
    const info = this.defaultKeys?.[this.provider];
    return info?.hasKey ? info : null;
  }

  /** Why Default cannot be chosen, or null when it can. */
  get defaultKeyUnavailableReason(): string | null {
    if (!this.defaultKeyInfo) {
      return `No default ${this.provider} key. Add one with API Keys in Admin → System Configs.`;
    }
    if ((this.baseUrl || '').trim()) {
      return 'A default key works only with the provider\'s own endpoint.';
    }
    return null;
  }

  /** The Default radio's description ids: its key line and, when it cannot be chosen, why. */
  get defaultKeyDescribedBy(): string | null {
    const ids = [
      this.defaultKeyInfo ? 'apiKeyChoiceDefaultDetail' : null,
      this.defaultKeyUnavailableReason !== null ? 'apiKeyChoiceDefaultReason' : null
    ].filter((id): id is string => id !== null);
    return ids.length > 0 ? ids.join(' ') : null;
  }

  /** The Default option's description: which key, and whether it is verified. */
  get defaultKeyDescription(): string {
    const info = this.defaultKeyInfo;
    if (!info) {
      return `The ${this.provider} default key`;
    }
    const hint = info.keyHint ? `, …${info.keyHint}` : '';
    return `The ${this.provider} default key${hint}${info.verified ? '' : ' (not verified)'}`;
  }

  /** The Custom option's description: which saved key, when there is one. */
  get customKeyDescription(): string {
    const hint = this.savedCustomKeyHint ? `, …${this.savedCustomKeyHint}` : '';
    return `A key for this configuration only${hint}`;
  }

  get usesDefaultKey(): boolean {
    return this.isAdmin && this.apiKeyChoice === 'default';
  }

  /** An existing configuration set to Default that is being moved to Custom: it needs its own key. */
  get customKeyRequired(): boolean {
    return this.isAdmin && this.mode === 'edit' && !!this.initialData?.useDefaultApiKey
      && this.apiKeyChoice === 'custom';
  }

  // Admin provider-trust fields. Nothing here is derived from the model; each records something
  // agreed with the provider account behind this configuration's key.
  readonly postures = CONFIDENTIALITY_POSTURES;
  confidentialityPosture = '';
  confidentialityNote: string | null = null;
  postureAgreementRef: string | null = null;
  /** A calendar date as the `<input type="date">` carries it. Non-empty is what grants verified status. */
  postureVerifiedUtc: string | null = null;
  dataRegion: string | null = null;

  /* Where this model's requests go. Empty is the provider's official endpoint. The server
     validates all three before storing them, so a rejected value comes back as a 400 rather
     than being saved and ignored. */
  baseUrl: string | null = null;
  customHeadersJson: string | null = null;
  /** Azure OpenAI only. Its presence also selects Azure's api-key header over a bearer token. */
  apiVersion: string | null = null;

  /** What the server allows here, so the form can say so before a save is refused. Null until loaded. */
  endpointPolicy: EndpointPolicySummaryDto | null = null;

  /** Advanced starts open only when something inside it is non-default; the user's toggle wins after that. */
  advancedOpen = false;

  get postureLabel(): string {
    return confidentialityPostureLabel(this.confidentialityPosture);
  }

  /** What separates the selected rung from the one below it. */
  get selectedPostureHint(): string {
    const match = this.postures.find(p => p.value === this.confidentialityPosture);
    return (match ?? this.postures[0]).hint;
  }

  /**
   * The same test the server applies: a date alone is not verification.
   * `ConfidentialityPostureService` treats a row as operator-verified only when the date is set
   * **and** the posture is something other than Unknown, so a badge on the date alone would
   * promise what the server does not grant.
   */
  get isPostureVerified(): boolean {
    return !!this.postureVerifiedUtc
      && !!this.confidentialityPosture
      && this.confidentialityPosture !== 'Unknown';
  }

  /** A verification date on an unestablished posture confirms nothing, so the form says so. */
  get hasEmptyVerifiedPosture(): boolean {
    return !!this.postureVerifiedUtc
      && (!this.confidentialityPosture || this.confidentialityPosture === 'Unknown');
  }

  /** Nothing recorded is not a warning, so the badge says so plainly rather than "Unverified". */
  get hasRecordedPosture(): boolean {
    return !!this.confidentialityPosture && this.confidentialityPosture !== 'Unknown';
  }

  get postureBadgeText(): string {
    if (!this.hasRecordedPosture && !this.postureVerifiedUtc) {
      return 'Not recorded';
    }
    return this.isPostureVerified
      ? `Verified ${this.postureVerifiedUtc}: ${this.postureLabel}`
      : `Recorded, unverified: ${this.postureLabel}`;
  }

  /** Unknown while the policy has not loaded, so a failed call leaves the form as it was. */
  get customEndpointsEnabled(): boolean {
    return this.endpointPolicy === null || this.endpointPolicy.customEndpointsEnabled;
  }

  get allowedHostPatternsText(): string {
    const patterns = this.endpointPolicy?.allowedHostPatterns ?? [];
    return patterns.length > 0 ? patterns.join(', ') : 'none';
  }

  get allowedHeaderNamesText(): string {
    const names = this.endpointPolicy?.allowedHeaderNames ?? [];
    return names.length > 0 ? names.join(', ') : 'none';
  }

  get modelRole(): number {
    return (this.roleChat ? 1 : 0) | (this.roleTitle ? 2 : 0) | (this.roleBenchmark ? 4 : 0);
  }

  set modelRole(val: number) {
    this.roleChat = (val & 1) === 1;
    this.roleTitle = (val & 2) === 2;
    this.roleBenchmark = (val & 4) === 4;
  }

  // State
  loadingModels = false;
  modelError = '';
  availableModels: ApiModelDto[] = [];
  selectedModelObj: ApiModelDto | null = null;
  
  // UI Selection State
  pickerModelSelect = '';
  pickerThinkingLevelSelect = '';
  pickerReasoningModeSelect = '';
  pickerReasoningSummarySelect = '';
  pickerServiceTierSelect = '';
  sortMode: 'alphabetical_asc' | 'alphabetical_desc' | 'created_asc' | 'created_desc' = 'created_desc';
  showApiKeyInfo = false;
  editingApiKey = false;
  deleteApiKey = false;

  /** The model id currently in effect, whether picked from the catalog or typed. */
  get currentModelId(): string {
    return this.pickerModelSelect === 'custom' ? this.customModelId : this.modelId;
  }

  /** The catalog-supplied name, or '' when the model is custom / not in the catalog. */
  get catalogDisplayName(): string {
    const m = this.selectedModelObj;
    if (!m) return '';
    return m.displayName || m.description || m.id;
  }

  getPreviewDisplayName(): string {
    switch (this.displayNameMode) {
      case 'model_id':
        return this.currentModelId;
      case 'custom':
        return this.customDisplayName.trim() || this.currentModelId;
      default:
        return this.catalogDisplayName || this.currentModelId;
    }
  }

  /** The value actually saved. Must never be empty: SystemAiApiConfiguration.DisplayName is non-nullable. */
  getEffectiveDisplayName(): string {
    return this.getPreviewDisplayName();
  }

  private isKnownMode(value: any): value is DisplayNameMode {
    return value === 'model_name' || value === 'model_id' || value === 'custom';
  }

  /** Legacy rows only: reconstruct the mode from the stored name. */
  private inferDisplayNameMode() {
    const stored = (this.displayName || '').trim();
    if (!stored) {
      this.displayNameMode = 'model_name';
      this.customDisplayName = '';
    } else if (this.catalogDisplayName && stored === this.catalogDisplayName) {
      this.displayNameMode = 'model_name';
      this.customDisplayName = '';
    } else if (stored === this.currentModelId) {
      this.displayNameMode = 'model_id';
      this.customDisplayName = '';
    } else {
      this.displayNameMode = 'custom';
      this.customDisplayName = stored;
    }
  }

  private resolveDisplayNameModeIfNeeded() {
    if (this.needsDisplayNameModeInference) {
      this.inferDisplayNameMode();
      this.needsDisplayNameModeInference = false;
    }
  }

  get sortedModels() {
    return [...this.availableModels].sort((a, b) => {
      if (a.isRecommended && !b.isRecommended) return -1;
      if (!a.isRecommended && b.isRecommended) return 1;
      if (a.isRecommended && b.isRecommended) {
        return (a.recommendationRank || 0) - (b.recommendationRank || 0);
      }

      if (this.sortMode === 'created_desc') {
        if (b.createdAt !== a.createdAt) {
          return b.createdAt - a.createdAt;
        }
        return b.id.localeCompare(a.id, undefined, { numeric: true, sensitivity: 'base' });
      }
      if (this.sortMode === 'created_asc') {
        if (a.createdAt !== b.createdAt) {
          return a.createdAt - b.createdAt;
        }
        return a.id.localeCompare(b.id, undefined, { numeric: true, sensitivity: 'base' });
      }
      if (this.sortMode === 'alphabetical_desc') {
        return b.id.localeCompare(a.id, undefined, { numeric: true, sensitivity: 'base' });
      }
      return a.id.localeCompare(b.id, undefined, { numeric: true, sensitivity: 'base' });
    });
  }

  private setAllToCustom() {
    if (this.modelId) {
      this.pickerModelSelect = 'custom';
      this.customModelId = this.modelId;
    }
    if (this.thinkingLevel) {
      this.pickerThinkingLevelSelect = 'custom';
      this.customThinkingLevel = this.thinkingLevel;
    }
    if (this.reasoningMode) {
      this.pickerReasoningModeSelect = 'custom';
      this.customReasoningMode = this.reasoningMode;
    }
    if (this.reasoningSummary) {
      this.pickerReasoningSummarySelect = 'custom';
      this.customReasoningSummary = this.reasoningSummary;
    }
    if (this.serviceTier) {
      this.pickerServiceTierSelect = 'custom';
      this.customServiceTier = this.serviceTier;
    }
  }

  ngOnInit() {
    if (this.isAdmin) {
      this.adminService.getEndpointPolicy().subscribe({
        next: (policy) => { this.endpointPolicy = policy; },
        error: () => { /* Left null: the endpoint fields behave as they did before this was reported. */ }
      });
    }

    if (this.initialProvider) {
      this.provider = this.initialProvider;
    } else if (this.providers.length > 0) {
      this.provider = this.providers[0];
    } else {
      this.provider = 'OpenAI';
    }

    if (this.initialData) {
      this.displayName = this.initialData.displayName || '';
      if (this.isKnownMode(this.initialData.displayNameMode)) {
        this.displayNameMode = this.initialData.displayNameMode;
        this.customDisplayName = this.displayNameMode === 'custom' ? (this.initialData.displayName || '') : '';
        this.needsDisplayNameModeInference = false;
      } else {
        this.needsDisplayNameModeInference = true;
      }
      this.modelId = this.initialData.modelId || '';
      this.thinkingLevel = this.initialData.thinkingLevel || '';
      this.reasoningMode = this.initialData.reasoningMode || '';
      this.reasoningSummary = this.initialData.reasoningSummary || '';
      this.serviceTier = this.initialData.serviceTier || '';
      this.maxInputTokens = this.initialData.maxInputTokens || null;
      this.maxOutputTokens = this.initialData.maxOutputTokens || null;
      this.pricingMode = this.initialData.pricingMode || 'default';
      this.inputPricePerMillion = this.initialData.inputPricePerMillion ?? null;
      this.outputPricePerMillion = this.initialData.outputPricePerMillion ?? null;
      this.cachedInputPricePerMillion = this.initialData.cachedInputPricePerMillion ?? null;
      
      if (this.isAdmin) {
        this.apiKey = ''; // Start blank for edit, user can update it
        this.hasApiKey = this.initialData.hasApiKey || false;
        this.savedCustomKeyHint = !this.initialData.useDefaultApiKey && this.hasApiKey ? (this.initialData.keyHint || null) : null;
        this.editingApiKey = !this.hasApiKey;
        this.isEnabled = this.initialData.isEnabled ?? true;
        this.isSystemWide = this.initialData.isSystemWide ?? false;
        this.modelRole = this.initialData.modelRole ?? 3;
        this.parallelExecutionMode = this.initialData.parallelExecutionMode ?? 2;
        this.note = this.initialData.note || null;
        this.confidentialityPosture = this.initialData.confidentialityPosture || '';
        this.confidentialityNote = this.initialData.confidentialityNote || null;
        this.postureAgreementRef = this.initialData.postureAgreementRef || null;
        this.postureVerifiedUtc = this.toDateInputValue(this.initialData.postureVerifiedUtc);
        this.dataRegion = this.initialData.dataRegion || null;
        this.baseUrl = this.initialData.baseUrl || null;
        this.customHeadersJson = this.initialData.customHeadersJson || null;
        this.apiVersion = this.initialData.apiVersion || null;
        this.apiKeyChoice = this.initialData.useDefaultApiKey ? 'default' : 'custom';
        this.reevaluateApiKeyChoice();
      }

      this.pickerModelSelect = this.modelId;
      this.pickerThinkingLevelSelect = this.thinkingLevel;
      this.pickerReasoningModeSelect = this.reasoningMode;
      this.pickerReasoningSummarySelect = this.reasoningSummary;
      this.pickerServiceTierSelect = this.serviceTier;
      
      if (!this.isAdmin || this.hasApiKey) {
        this.fetchModels(true);
      } else {
        this.setAllToCustom();
        this.resolveDisplayNameModeIfNeeded();
      }
    } else {
      // Add mode
      if (!this.isAdmin) {
        this.fetchModels();
      } else {
        this.reevaluateApiKeyChoice();
      }
    }

    this.advancedOpen = this.hasNonDefaultAdvancedValues();
    this.initialized = true;
  }

  ngOnChanges(changes: SimpleChanges): void {
    if (changes['defaultKeys'] && this.initialized) {
      this.reevaluateApiKeyChoice();
    }
  }

  /**
   * Keeps the key choice possible: Default moves to Custom when it becomes unavailable. Until the
   * administrator picks, Default is preferred wherever it is available — for a new configuration,
   * and for one already set to Default.
   */
  private reevaluateApiKeyChoice(): void {
    if (!this.isAdmin) {
      return;
    }
    const available = this.defaultKeyUnavailableReason === null;
    if (this.apiKeyChoice === 'default' && !available) {
      this.setApiKeyChoice('custom');
      return;
    }
    const prefersDefault = !this.apiKeyChoiceTouched
      && (this.mode === 'add' || !!this.initialData?.useDefaultApiKey);
    if (this.apiKeyChoice === 'custom' && available && prefersDefault) {
      this.setApiKeyChoice('default');
    }
  }

  private setApiKeyChoice(choice: ApiKeyChoice): void {
    this.apiKeyChoice = choice;
    this.customKeyError = null;
    if (this.customKeyRequired) {
      // Its stored key is the default key's copy, so it needs a key of its own.
      this.editingApiKey = true;
      this.deleteApiKey = false;
    }
  }

  onApiKeyChoiceChange(choice: ApiKeyChoice): void {
    if (choice === 'default' && this.defaultKeyUnavailableReason !== null) {
      return;
    }
    this.apiKeyChoiceTouched = true;
    this.setApiKeyChoice(choice);
  }

  onBaseUrlChange(value: string | null): void {
    this.baseUrl = value;
    this.reevaluateApiKeyChoice();
  }

  onApiKeyInput(value: string): void {
    if (this.customKeyError && (value || '').trim()) {
      this.customKeyError = null;
    }
  }

  /** Whether anything inside the Advanced section departs from its default. Read once, in ngOnInit. */
  hasNonDefaultAdvancedValues(): boolean {
    const filled = (v: string | null | undefined) => !!v && v.trim().length > 0;
    if (this.pricingMode !== 'default') return true;
    // The non-admin form never loads the fields below, and leaves parallelExecutionMode at its default.
    if (!this.isAdmin) return false;
    return this.parallelExecutionMode !== 2
      || (!!this.confidentialityPosture && this.confidentialityPosture !== 'Unknown')
      || filled(this.confidentialityNote) || filled(this.postureAgreementRef)
      || filled(this.dataRegion) || filled(this.postureVerifiedUtc)
      || filled(this.baseUrl) || filled(this.apiVersion) || filled(this.customHeadersJson);
  }

  /** Keeps the bound value in step with the element so a later render cannot undo the user's click. */
  onAdvancedToggle(event: Event): void {
    this.advancedOpen = (event.target as HTMLDetailsElement).open;
  }

  onProviderChange() {
    if (this.mode === 'edit') {
      return;
    }
    this.availableModels = [];
    this.selectedModelObj = null;
    this.modelError = '';
    
    this.thinkingLevel = '';
    this.customThinkingLevel = '';
    this.pickerThinkingLevelSelect = '';
    this.reasoningMode = '';
    this.customReasoningMode = '';
    this.pickerReasoningModeSelect = '';
    this.reasoningSummary = '';
    this.customReasoningSummary = '';
    this.pickerReasoningSummarySelect = '';
    this.serviceTier = '';
    this.customServiceTier = '';
    this.pickerServiceTierSelect = '';
    this.maxInputTokens = null;
    this.maxOutputTokens = null;
    this.customModelId = '';
    this.modelId = '';
    this.pickerModelSelect = '';
    this.displayNameMode = 'model_name';
    this.customDisplayName = '';

    if (!this.isAdmin) {
      this.fetchModels();
    } else {
      this.reevaluateApiKeyChoice();
      if (this.usesDefaultKey || this.apiKey) {
        this.fetchModels();
      }
    }
  }

  onCheckModels() {
    if (this.isAdmin && !this.usesDefaultKey && !this.apiKey && !this.hasApiKey) {
       this.modelError = 'Please enter an API Key first.';
       return;
    }
    this.fetchModels();
  }

  fetchModels(isInitializingEdit = false) {
    if (this.isAdmin && !this.usesDefaultKey && !this.apiKey && !this.hasApiKey && this.mode === 'add') {
       if (!isInitializingEdit) {
           this.modelError = 'Please enter an API Key first.';
       }
       return;
    }

    this.loadingModels = true;
    this.modelError = '';
    
    // With Default the server uses the provider's default key, never one typed here.
    const keyToSend = this.isAdmin && !this.usesDefaultKey ? this.apiKey : '';
    const systemConfigId = this.isAdmin ? this.initialData?.id : undefined;

    /* The endpoint as it stands in the form, so the check interrogates what is about to be
       saved. Without this a created configuration is checked against the provider's public API,
       which is exactly the outcome the listing is supposed to rule out: a key that works there
       says nothing about a gateway. */
    const endpoint = this.isAdmin
      ? {
          baseUrl: (this.baseUrl || '').trim() || null,
          customHeadersJson: (this.customHeadersJson || '').trim() || null,
          apiVersion: (this.apiVersion || '').trim() || null
        }
      : undefined;

    this.settingsService.getAvailableModels(
      this.provider, keyToSend, systemConfigId, endpoint, this.usesDefaultKey || undefined).subscribe({
      next: (models) => {
        this.availableModels = models;
        this.loadingModels = false;
        if (this.availableModels.length === 0) {
          this.modelError = 'No models available or API key not configured.';
          if (isInitializingEdit) {
            this.setAllToCustom();
            this.resolveDisplayNameModeIfNeeded();
          }
          return;
        }

        if (isInitializingEdit) {
           this.selectedModelObj = this.availableModels.find(m => m.id === this.modelId) || null;
           if (this.selectedModelObj) {
              this.pickerModelSelect = this.modelId;
           } else {
              this.pickerModelSelect = 'custom';
              this.customModelId = this.modelId;
           }
           
           if (this.thinkingLevel && (!this.selectedModelObj || !this.selectedModelObj.supportedThinkingLevels?.includes(this.thinkingLevel))) {
              this.pickerThinkingLevelSelect = 'custom';
              this.customThinkingLevel = this.thinkingLevel;
           }
           if (this.reasoningMode && (!this.selectedModelObj || !this.selectedModelObj.supportedReasoningModes?.includes(this.reasoningMode))) {
              this.pickerReasoningModeSelect = 'custom';
              this.customReasoningMode = this.reasoningMode;
           }
           if (this.reasoningSummary && (!this.selectedModelObj || !this.selectedModelObj.supportedReasoningSummaries?.includes(this.reasoningSummary))) {
              this.pickerReasoningSummarySelect = 'custom';
              this.customReasoningSummary = this.reasoningSummary;
           }
           if (this.serviceTier) {
              const supported = (this.selectedModelObj?.supportedServiceTiers && this.selectedModelObj.supportedServiceTiers.length > 0)
                ? this.selectedModelObj.supportedServiceTiers
                : this.getProviderServiceTiers();
              if (!supported.includes(this.serviceTier)) {
                this.pickerServiceTierSelect = 'custom';
                this.customServiceTier = this.serviceTier;
              }
           }
           this.resolveDisplayNameModeIfNeeded();
        } else {
           if (this.sortedModels.length > 0) {
              this.pickerModelSelect = this.sortedModels[0].id;
              this.onPickerModelSelect();
           } else {
              this.pickerModelSelect = 'custom';
              this.onPickerModelSelect();
           }
        }
      },
      error: (err) => {
        this.loadingModels = false;
        this.modelError = err.error?.message || err.message || 'Error fetching models.';
        if (isInitializingEdit) {
          this.setAllToCustom();
          this.resolveDisplayNameModeIfNeeded();
        }
      }
    });
  }

  onPickerModelSelect() {
    if (this.pickerModelSelect !== 'custom') {
      this.modelId = this.pickerModelSelect;
    } else {
      this.modelId = '';
    }
    
    this.selectedModelObj = this.availableModels.find(m => m.id === this.modelId) || null;
    const isEditPreserveMode = this.mode === 'edit';

    if (isEditPreserveMode) {
      const currentThinking = this.pickerThinkingLevelSelect === 'custom' ? this.customThinkingLevel : this.thinkingLevel;
      const currentReasoningMode = this.pickerReasoningModeSelect === 'custom' ? this.customReasoningMode : this.reasoningMode;
      const currentReasoningSummary = this.pickerReasoningSummarySelect === 'custom' ? this.customReasoningSummary : this.reasoningSummary;
      const currentServiceTier = this.pickerServiceTierSelect === 'custom' ? this.customServiceTier : this.serviceTier;

      if (this.selectedModelObj) {
        // Thinking Level
        const supportedThinking = this.selectedModelObj.supportedThinkingLevels || [];
        if (!currentThinking) {
          this.thinkingLevel = '';
          this.pickerThinkingLevelSelect = '';
          this.customThinkingLevel = '';
        } else if (supportedThinking.includes(currentThinking)) {
          this.thinkingLevel = currentThinking;
          this.pickerThinkingLevelSelect = currentThinking;
          this.customThinkingLevel = '';
        } else {
          if (supportedThinking.length > 0) {
            if (this.selectedModelObj.recommendedThinkingLevel && supportedThinking.includes(this.selectedModelObj.recommendedThinkingLevel)) {
              this.thinkingLevel = this.selectedModelObj.recommendedThinkingLevel;
            } else {
              this.thinkingLevel = supportedThinking.includes('medium') ? 'medium' : supportedThinking[0];
            }
            this.pickerThinkingLevelSelect = this.thinkingLevel;
          } else {
            this.thinkingLevel = '';
            this.pickerThinkingLevelSelect = '';
          }
          this.customThinkingLevel = '';
        }

        // Reasoning Mode
        const supportedReasoningModes = this.selectedModelObj.supportedReasoningModes || [];
        if (!currentReasoningMode) {
          this.reasoningMode = '';
          this.pickerReasoningModeSelect = '';
          this.customReasoningMode = '';
        } else if (supportedReasoningModes.includes(currentReasoningMode)) {
          this.reasoningMode = currentReasoningMode;
          this.pickerReasoningModeSelect = currentReasoningMode;
          this.customReasoningMode = '';
        } else {
          if (supportedReasoningModes.length > 0) {
            this.reasoningMode = supportedReasoningModes.includes('medium') ? 'medium' : supportedReasoningModes[0];
            this.pickerReasoningModeSelect = this.reasoningMode;
          } else {
            this.reasoningMode = '';
            this.pickerReasoningModeSelect = '';
          }
          this.customReasoningMode = '';
        }

        // Reasoning Summary
        const supportedReasoningSummaries = this.selectedModelObj.supportedReasoningSummaries || [];
        if (!currentReasoningSummary) {
          this.reasoningSummary = '';
          this.pickerReasoningSummarySelect = '';
          this.customReasoningSummary = '';
        } else if (supportedReasoningSummaries.includes(currentReasoningSummary)) {
          this.reasoningSummary = currentReasoningSummary;
          this.pickerReasoningSummarySelect = currentReasoningSummary;
          this.customReasoningSummary = '';
        } else {
          if (supportedReasoningSummaries.length > 0) {
            this.reasoningSummary = supportedReasoningSummaries.includes('auto') ? 'auto' : supportedReasoningSummaries[0];
            this.pickerReasoningSummarySelect = this.reasoningSummary;
          } else {
            this.reasoningSummary = '';
            this.pickerReasoningSummarySelect = '';
          }
          this.customReasoningSummary = '';
        }

        // Service Tier
        const supportedTiers = this.selectedModelObj.supportedServiceTiers || this.getProviderServiceTiers();
        if (!currentServiceTier || supportedTiers.includes(currentServiceTier)) {
          this.serviceTier = currentServiceTier;
          this.pickerServiceTierSelect = currentServiceTier;
          this.customServiceTier = '';
        } else {
          this.serviceTier = '';
          this.pickerServiceTierSelect = '';
          this.customServiceTier = '';
        }

        // Token Clamping
        if (this.maxInputTokens !== null && typeof this.selectedModelObj.maxInputTokens === 'number') {
          if (this.maxInputTokens > this.selectedModelObj.maxInputTokens) {
            this.maxInputTokens = this.selectedModelObj.maxInputTokens;
          }
        }
        if (this.maxOutputTokens !== null && typeof this.selectedModelObj.maxOutputTokens === 'number') {
          if (this.maxOutputTokens > this.selectedModelObj.maxOutputTokens) {
            this.maxOutputTokens = this.selectedModelObj.maxOutputTokens;
          }
        }
      } else {
        // "Custom..." model selected: preserve current values into custom fields
        this.thinkingLevel = '';
        this.pickerThinkingLevelSelect = currentThinking ? 'custom' : '';
        this.customThinkingLevel = currentThinking;

        this.reasoningMode = '';
        this.pickerReasoningModeSelect = currentReasoningMode ? 'custom' : '';
        this.customReasoningMode = currentReasoningMode;

        this.reasoningSummary = '';
        this.pickerReasoningSummarySelect = currentReasoningSummary ? 'custom' : '';
        this.customReasoningSummary = currentReasoningSummary;

        this.serviceTier = '';
        this.pickerServiceTierSelect = currentServiceTier ? 'custom' : '';
        this.customServiceTier = currentServiceTier;
      }
    } else {
      // Add mode or after provider change (fresh defaults)
      if (this.selectedModelObj) {
        if (this.selectedModelObj.supportedThinkingLevels && this.selectedModelObj.supportedThinkingLevels.length > 0) {
          if (this.selectedModelObj.recommendedThinkingLevel && this.selectedModelObj.supportedThinkingLevels.includes(this.selectedModelObj.recommendedThinkingLevel)) {
            this.thinkingLevel = this.selectedModelObj.recommendedThinkingLevel;
          } else {
            this.thinkingLevel = this.selectedModelObj.supportedThinkingLevels.includes('medium') 
              ? 'medium' 
              : this.selectedModelObj.supportedThinkingLevels[0];
          }
          this.pickerThinkingLevelSelect = this.thinkingLevel;
        } else {
          this.thinkingLevel = '';
          this.pickerThinkingLevelSelect = '';
        }
        
        if (this.selectedModelObj.supportedReasoningModes && this.selectedModelObj.supportedReasoningModes.length > 0) {
          this.reasoningMode = this.selectedModelObj.supportedReasoningModes.includes('medium') 
            ? 'medium' 
            : this.selectedModelObj.supportedReasoningModes[0];
          this.pickerReasoningModeSelect = this.reasoningMode;
        } else {
          this.reasoningMode = '';
          this.pickerReasoningModeSelect = '';
        }

        if (this.selectedModelObj.supportedReasoningSummaries && this.selectedModelObj.supportedReasoningSummaries.length > 0) {
          this.reasoningSummary = this.selectedModelObj.supportedReasoningSummaries.includes('auto') 
            ? 'auto' 
            : this.selectedModelObj.supportedReasoningSummaries[0];
          this.pickerReasoningSummarySelect = this.reasoningSummary;
        } else {
          this.reasoningSummary = '';
          this.pickerReasoningSummarySelect = '';
        }
        
        this.serviceTier = '';
        this.pickerServiceTierSelect = '';
        
        this.maxInputTokens = this.selectedModelObj.maxInputTokens || null;
        this.maxOutputTokens = this.selectedModelObj.maxOutputTokens || null;
      } else {
        this.thinkingLevel = '';
        this.pickerThinkingLevelSelect = '';
        this.reasoningMode = '';
        this.pickerReasoningModeSelect = '';
        this.reasoningSummary = '';
        this.pickerReasoningSummarySelect = '';
        this.serviceTier = '';
        this.pickerServiceTierSelect = '';
      }
    }
  }

  onPickerThinkingLevelChange() {
    if (this.pickerThinkingLevelSelect !== 'custom') {
      this.thinkingLevel = this.pickerThinkingLevelSelect;
    } else {
      this.thinkingLevel = ''; 
    }
  }

  onPickerReasoningModeChange() {
    if (this.pickerReasoningModeSelect !== 'custom') {
      this.reasoningMode = this.pickerReasoningModeSelect;
    } else {
      this.reasoningMode = ''; 
    }
  }

  onPickerReasoningSummaryChange() {
    if (this.pickerReasoningSummarySelect !== 'custom') {
      this.reasoningSummary = this.pickerReasoningSummarySelect;
    } else {
      this.reasoningSummary = ''; 
    }
  }

  onPickerServiceTierChange() {
    if (this.pickerServiceTierSelect !== 'custom') {
      this.serviceTier = this.pickerServiceTierSelect;
    } else {
      this.serviceTier = ''; 
    }
  }

  getProviderServiceTiers(): string[] {
    if (this.provider === 'OpenAI') {
      return ['auto', 'default', 'flex', 'priority', 'fast'];
    } else if (this.provider === 'Anthropic') {
      return ['auto', 'standard_only'];
    } else if (this.provider === 'Google') {
      return ['priority', 'flex', 'standard', 'deferred'];
    }
    return [];
  }

  onSortChange() {
    if (this.sortedModels.length > 0) {
      this.pickerModelSelect = this.sortedModels[0].id;
      this.onPickerModelSelect();
    }
  }

  /** Label for the "Default" option: states what Default will actually do, when that is knowable. */
  get defaultThinkingLevelLabel(): string {
    const lvl = this.selectedModelObj?.defaultThinkingLevel;
    return lvl ? `Default (Adaptive, ${this.formatThinkingLevel(lvl)})` : 'Default';
  }

  readonly formatThinkingLevel = formatThinkingLevel;

  formatServiceTier(tier: string): string {
    if (!tier) return 'None (Default)';
    if (tier.toLowerCase() === 'standard_only') return 'Standard Only';
    return tier.charAt(0).toUpperCase() + tier.slice(1);
  }

  toggleApiKeyInfo() {
    this.showApiKeyInfo = !this.showApiKeyInfo;
  }

  onCancel() {
    this.cancel.emit();
  }

  onSave() {
    this.modelError = '';
    this.resolveDisplayNameModeIfNeeded();
    const finalModelId = this.pickerModelSelect === 'custom' ? this.customModelId : this.modelId;
    const finalThinkingLevel = this.pickerThinkingLevelSelect === 'custom' ? this.customThinkingLevel : this.thinkingLevel;
    const finalReasoningMode = this.pickerReasoningModeSelect === 'custom' ? this.customReasoningMode : this.reasoningMode;
    const finalReasoningSummary = this.pickerReasoningSummarySelect === 'custom' ? this.customReasoningSummary : this.reasoningSummary;
    const finalServiceTier = this.pickerServiceTierSelect === 'custom' ? this.customServiceTier : this.serviceTier;
    
    if (!finalModelId) {
        this.modelError = 'Model is required.';
        return;
    }

    const finalDisplayName = this.getEffectiveDisplayName();

    if (!finalDisplayName) {
      this.modelError = 'Display Name could not be resolved. Choose Custom and enter a name.';
      return;
    }

    if (this.isAdmin) {
      if (this.modelRole === 0) {
        this.modelError = 'Select at least one role.';
        return;
      }
      if (!/^[a-zA-Z0-9 _\-.]+$/.test(finalDisplayName)) {
        this.modelError = this.displayNameMode === 'custom'
          ? 'Display Name can only contain letters, numbers, spaces, underscores, dashes, and dots.'
          : `The resolved name "${finalDisplayName}" contains characters that are not allowed. Choose Custom and enter a name.`;
        return;
      }
      if (this.customKeyRequired && !this.apiKey.trim()) {
        this.customKeyError = 'Enter a key for this configuration, or choose Default key.';
        return;
      }
    }

    const result: AiModelFormResult = {
      displayName: finalDisplayName,
      displayNameMode: this.displayNameMode,
      provider: this.provider,
      modelId: finalModelId,
      thinkingLevel: finalThinkingLevel || null,
      reasoningMode: finalReasoningMode || null,
      reasoningSummary: finalReasoningSummary || null,
      serviceTier: finalServiceTier || null,
      maxInputTokens: this.maxInputTokens,
      maxOutputTokens: this.maxOutputTokens,
      pricingMode: this.pricingMode,
      inputPricePerMillion: this.inputPricePerMillion,
      outputPricePerMillion: this.outputPricePerMillion,
      cachedInputPricePerMillion: this.cachedInputPricePerMillion
    };

    if (this.isAdmin) {
      // With Default the server copies the provider's default key, so no key is sent.
      result.useDefaultApiKey = this.usesDefaultKey;
      if (!this.usesDefaultKey) {
        if (this.deleteApiKey) {
          result.apiKey = '';
        } else if (this.editingApiKey) {
          result.apiKey = this.apiKey;
        }
      }
      result.isEnabled = this.isEnabled;
      result.isSystemWide = this.isSystemWide;
      result.modelRole = this.modelRole;
      result.parallelExecutionMode = this.parallelExecutionMode;
      result.note = this.note;
      result.confidentialityPosture = this.confidentialityPosture || null;
      result.confidentialityNote = (this.confidentialityNote || '').trim() || null;
      result.postureAgreementRef = (this.postureAgreementRef || '').trim() || null;
      result.postureVerifiedUtc = this.postureVerifiedUtc || null;
      result.dataRegion = (this.dataRegion || '').trim() || null;
      result.baseUrl = (this.baseUrl || '').trim() || null;
      result.customHeadersJson = (this.customHeadersJson || '').trim() || null;
      result.apiVersion = (this.apiVersion || '').trim() || null;
    }

    this.save.emit(result);
  }

  getReasoningSummaryDefaultLabel(): string {
    if (this.provider === 'Anthropic') {
      return 'Default (Full Thinking)';
    }
    return 'None';
  }

  onPricingModeChange() {
    if (this.pricingMode === 'custom' && this.selectedModelObj?.defaultPricing) {
      this.inputPricePerMillion = this.selectedModelObj.defaultPricing.inputPerMillion ?? null;
      this.outputPricePerMillion = this.selectedModelObj.defaultPricing.outputPerMillion ?? null;
      this.cachedInputPricePerMillion = this.selectedModelObj.defaultPricing.cachedInputPerMillion ?? null;
    }
  }

  /** Narrows a stored ISO timestamp to the `yyyy-MM-dd` an `<input type="date">` accepts. */
  private toDateInputValue(value: string | null | undefined): string | null {
    if (!value) return null;
    const match = /^(\d{4}-\d{2}-\d{2})/.exec(value);
    return match ? match[1] : null;
  }

  formatRate(val: number | null | undefined): string {
    if (val == null) return '$0.00';
    return `$${new Intl.NumberFormat('en-US', {
      minimumFractionDigits: 2,
      maximumFractionDigits: 6
    }).format(val)}`;
  }
}
