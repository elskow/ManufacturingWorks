{{- define "mw.name" -}}
{{- default .Chart.Name .Values.nameOverride | trunc 63 | trimSuffix "-" -}}
{{- end -}}

{{- define "mw.fullname" -}}
{{- if .Values.fullnameOverride -}}
{{- .Values.fullnameOverride | trunc 63 | trimSuffix "-" -}}
{{- else -}}
{{- $name := default .Chart.Name .Values.nameOverride -}}
{{- if contains $name .Release.Name -}}
{{- .Release.Name | trunc 63 | trimSuffix "-" -}}
{{- else -}}
{{- printf "%s-%s" .Release.Name $name | trunc 63 | trimSuffix "-" -}}
{{- end -}}
{{- end -}}
{{- end -}}

{{- define "mw.chart" -}}
{{- printf "%s-%s" .Chart.Name .Chart.Version | replace "+" "_" | trunc 63 | trimSuffix "-" -}}
{{- end -}}

{{- define "mw.labels" -}}
helm.sh/chart: {{ include "mw.chart" . }}
app.kubernetes.io/name: {{ include "mw.name" . }}
app.kubernetes.io/instance: {{ .Release.Name }}
app.kubernetes.io/version: {{ .Chart.AppVersion | quote }}
app.kubernetes.io/managed-by: {{ .Release.Service }}
{{- end -}}

{{- define "mw.selectorLabels" -}}
app.kubernetes.io/name: {{ include "mw.name" . }}
app.kubernetes.io/instance: {{ .Release.Name }}
{{- end -}}

{{- define "mw.apiImage" -}}
{{- printf "%s:%s" .Values.images.api.repository (.Values.images.api.tag | default .Chart.AppVersion) -}}
{{- end -}}

{{- define "mw.webImage" -}}
{{- printf "%s:%s" .Values.images.web.repository (.Values.images.web.tag | default .Chart.AppVersion) -}}
{{- end -}}

{{- define "mw.attachmentsClaim" -}}
{{- if .Values.persistence.attachments.existingClaim -}}
{{- .Values.persistence.attachments.existingClaim -}}
{{- else -}}
{{- printf "%s-attachments" (include "mw.fullname" .) -}}
{{- end -}}
{{- end -}}

{{- define "mw.apiDataProtectionClaim" -}}
{{- if .Values.persistence.apiDataProtection.existingClaim -}}
{{- .Values.persistence.apiDataProtection.existingClaim -}}
{{- else -}}
{{- printf "%s-api-dp-keys" (include "mw.fullname" .) -}}
{{- end -}}
{{- end -}}

{{- define "mw.webDataProtectionClaim" -}}
{{- if .Values.persistence.webDataProtection.existingClaim -}}
{{- .Values.persistence.webDataProtection.existingClaim -}}
{{- else -}}
{{- printf "%s-web-dp-keys" (include "mw.fullname" .) -}}
{{- end -}}
{{- end -}}
