// Auth Types
export interface User {
  id: string;
  email: string;
  name: string;
  createdAt: string;
}

// Sign-in methods linked to one profile (#712)
export type SignInMethod = "email" | "google";

export interface LinkedIdentity {
  method: SignInMethod | null;
  maskedEmail: string;
  linkedAt: string;
  currentSession: boolean;
}

export interface PendingIdentityLink {
  method: SignInMethod;
  maskedEmail: string;
  replacesExisting: boolean;
  expiresAt: string;
}

// Billing Types
export type SubscriptionTier = "free" | "professional" | "recruiter_pro";

export interface FeatureUsageStatus {
  feature: string;
  used: number;
  limit: number | null;
}

export interface UsageStatus {
  subscriptionTier: SubscriptionTier;
  subscriptionStatus?: string;
  subscriptionCurrentPeriodEnd?: string;
  subscriptionCancellationEventId?: string | null;
  subscriptionCancelAtPeriodEnd: boolean;
  usage: FeatureUsageStatus[];
}

// Message Analysis Types
export interface AnalyzeMessageRequest {
  recruiterMessage: string;
  companyName?: string;
  jobTitle?: string;
}

export type MessageAnalysisRequest = AnalyzeMessageRequest;

export interface AnalyzeMessageResponse {
  compensationMentioned: string;
  jobType: string;
  redFlags: string[];
  questionsToAsk: string[];
  suggestedResponse: string;
  opportunityScore: number;
}

// Reply Types
export interface GenerateReplyRequest {
  replyType: string;
  recruiterMessage: string;
  candidateMinimumPay?: number;
  preferredWorkArrangement?: string;
  notes?: string;
}

export interface GenerateReplyResponse {
  reply: string;
  tone: string;
  generatedReply?: string;
  replyType?: string;
}

// Comparison Types
export interface JobOffer {
  id?: string;
  company: string;
  jobTitle?: string;
  salary?: number;
  hourlyRate?: number;
  compensationType?: string;
  contractLengthMonths?: number;
  benefitsEstimate?: number;
  commuteTimeMinutes?: number;
  workArrangement?: string;
  notes?: string;
  salaryMin?: number;
  salaryMax?: number;
  benefits?: string[];
  startDate?: string;
}

export interface CompareOffersRequest {
  offerOne: JobOffer;
  offerTwo: JobOffer;
}

export interface CompareOffersResponse {
  estimatedAnnualValueOne?: number;
  estimatedAnnualValueTwo?: number;
  prosOne?: string[];
  prosTwo?: string[];
  consOne?: string[];
  consTwo?: string[];
  riskLevelOne?: string;
  riskLevelTwo?: string;
  recommendation?: string;
  bestOffer?: string;
  comparison?: string;
  scoreOne?: number;
  scoreTwo?: number;
}

// Toast Types
export interface Toast {
  id: string;
  message: string;
  type: "success" | "error" | "info" | "warning";
  duration?: number;
}

// API Response Types
export interface ApiResponse<T> {
  data: T;
  status: number;
  message?: string;
}

// Gmail Recruiting Agent Types
export interface GmailStatus {
  isConnected: boolean;
  canWriteDrafts?: boolean;
  googleAccountEmail?: string;
  status?: string;
  lastSyncedAt?: string;
  lastSyncStatus?: string;
  lastSyncError?: string;
}

export interface ApiError {
  message: string;
  status: number;
  data?: unknown;
}

export type EmploymentType = "w2" | "c2c" | "1099" | "fte";
export type WorkMode = "remote" | "hybrid" | "onsite";
export type FactField =
  | "rate"
  | "employment_type"
  | "work_mode"
  | "location"
  | "end_client"
  | "duration";

export interface CareerProfile {
  targetTitles: string[];
  skills: string[];
  minW2HourlyRate: number | null;
  minC2CHourlyRate: number | null;
  minSalary: number | null;
  employmentTypes: EmploymentType[];
  workModes: WorkMode[];
  allowedLocations: string[];
  minContractMonths: number | null;
  dealBreakerKeywords: string[];
  blockedCompanies: string[];
  mustKnowFields: FactField[];
  tone: string | null;
  signature: string | null;
  discloseMinRate: boolean;
  autoSendRequestInfo: boolean;
  autoSendDecline: boolean;
  dailySendCap: number;
  paused: boolean;
}

export type TriageState = "qualified" | "needs_info" | "below_bar" | "ignored";

export interface RecruiterFacts {
  isRecruiter: boolean;
  title?: string | null;
  company?: string | null;
  endClient?: string | null;
  employmentType?: string | null;
  rateMin?: number | null;
  rateMax?: number | null;
  rateUnit?: string | null;
  location?: string | null;
  workMode?: string | null;
  durationMonths?: number | null;
  recruiterName?: string | null;
  agency?: string | null;
  skills: string[];
}

export interface RecruiterThread {
  id: string;
  gmailThreadId: string;
  subject?: string | null;
  recruiterEmail?: string | null;
  state: TriageState;
  facts?: RecruiterFacts | null;
  missingFields: FactField[];
  reasons: string[];
  hasDraft: boolean;
  draftCreatedAt?: string | null;
  lastMessageAt: string;
}
