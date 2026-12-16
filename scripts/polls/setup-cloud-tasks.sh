#!/usr/bin/env bash
# One-time Cloud Tasks setup for poll deadlines (specs/polls.md).
# Dry run by default: prints the commands. Run with CONFIRM=yes to execute.
#   PROJECT=turf-timer CONFIRM=yes scripts/polls/setup-cloud-tasks.sh
set -euo pipefail

PROJECT="${PROJECT:-turf-timer}"
LOCATION="${LOCATION:-us-central1}"
QUEUE="${QUEUE:-poll-deadlines}"
SA_NAME="${SA_NAME:-poll-tasks}"
SA="${SA_NAME}@${PROJECT}.iam.gserviceaccount.com"

run() {
  echo "+ $*"
  if [ "${CONFIRM:-}" = "yes" ]; then "$@"; fi
}

if [ "${CONFIRM:-}" != "yes" ]; then
  echo "DRY RUN for project $PROJECT (set CONFIRM=yes to execute)"
fi

PROJECT_NUMBER="$(gcloud projects describe "$PROJECT" --format='value(projectNumber)' 2>/dev/null || echo PROJECT_NUMBER)"
# 2nd gen functions run as the default compute service account unless configured otherwise.
RUNTIME_SA="${RUNTIME_SA:-${PROJECT_NUMBER}-compute@developer.gserviceaccount.com}"

run gcloud services enable cloudtasks.googleapis.com --project "$PROJECT"

run gcloud tasks queues create "$QUEUE" --location "$LOCATION" --project "$PROJECT" \
  --max-attempts 8 --min-backoff 10s --max-backoff 3600s --max-doublings 5 --max-retry-duration 86400s

run gcloud iam service-accounts create "$SA_NAME" --project "$PROJECT" \
  --display-name "Turf Timer poll deadline tasks"

# The functions runtime may enqueue/delete tasks on the queue...
run gcloud tasks queues add-iam-policy-binding "$QUEUE" --location "$LOCATION" --project "$PROJECT" \
  --member "serviceAccount:$RUNTIME_SA" --role roles/cloudtasks.enqueuer
run gcloud tasks queues add-iam-policy-binding "$QUEUE" --location "$LOCATION" --project "$PROJECT" \
  --member "serviceAccount:$RUNTIME_SA" --role roles/cloudtasks.taskDeleter
# ...and mint OIDC tokens as the poll-tasks service account.
run gcloud iam service-accounts add-iam-policy-binding "$SA" --project "$PROJECT" \
  --member "serviceAccount:$RUNTIME_SA" --role roles/iam.serviceAccountUser

echo "Done. Then deploy: firebase deploy --only functions:onPollWritten,functions:closePollAtDeadline,functions:sendChatNotification --project $PROJECT"
