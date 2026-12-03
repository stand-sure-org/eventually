#!/usr/bin/env bash
# Review-thread helper for the Claude review job (claude-code-review.yml).
#
# The GraphQL queries live here, so the agent's command line has no braces: Claude Code's Bash
# safety check blocks brace expansion even for allow-listed commands.
#
#   review-threads.sh list <owner> <repo> <pr>     unresolved threads: id, author, path:line, first line
#   review-threads.sh reply <thread-id> <body>     reply in a thread you started
#   review-threads.sh resolve <thread-id>          resolve a thread you started
#
# reply and resolve refuse a thread whose first comment is not by the review bot
# (REVIEW_BOT_LOGIN, default "claude"; GraphQL reports bot logins without "[bot]").
# shellcheck disable=SC2016 # GraphQL variables and jq expressions are single-quoted on purpose.
set -euo pipefail

bot="${REVIEW_BOT_LOGIN:-claude}"

usage() {
  sed -n '7,9p' "$0" | sed 's/^# *//' >&2
  exit 2
}

require_own_thread() {
  local author
  author=$(gh api graphql \
    -f query='query($t:ID!){node(id:$t){... on PullRequestReviewThread{comments(first:1){nodes{author{login}}}}}}' \
    -f t="$1" -q '.data.node.comments.nodes[0].author.login')
  if [ "$author" != "$bot" ] && [ "$author" != "${bot}[bot]" ]; then
    echo "refused: thread $1 was started by '$author', not '$bot'" >&2
    exit 1
  fi
}

cmd="${1:-}"
case "$cmd" in
  list)
    [ $# -eq 4 ] || usage
    gh api graphql \
      -f query='query($o:String!,$r:String!,$n:Int!){repository(owner:$o,name:$r){pullRequest(number:$n){reviewThreads(first:100){nodes{id isResolved comments(first:1){nodes{author{login} path line originalLine body}}}}}}}' \
      -f o="$2" -f r="$3" -F n="$4" \
      -q '.data.repository.pullRequest.reviewThreads.nodes[] | select(.isResolved | not) | .comments.nodes[0] as $c | "\(.id)\t\($c.author.login)\t\($c.path):\($c.line // $c.originalLine)\t\($c.body | split("\n")[0])"'
    ;;
  reply)
    [ $# -eq 3 ] || usage
    require_own_thread "$2"
    gh api graphql \
      -f query='mutation($t:ID!,$b:String!){addPullRequestReviewThreadReply(input:{pullRequestReviewThreadId:$t,body:$b}){comment{url}}}' \
      -f t="$2" -f b="$3" -q '.data.addPullRequestReviewThreadReply.comment.url'
    ;;
  resolve)
    [ $# -eq 2 ] || usage
    require_own_thread "$2"
    gh api graphql \
      -f query='mutation($t:ID!){resolveReviewThread(input:{threadId:$t}){thread{isResolved}}}' \
      -f t="$2" -q '"resolved=\(.data.resolveReviewThread.thread.isResolved)"'
    ;;
  *)
    usage
    ;;
esac
